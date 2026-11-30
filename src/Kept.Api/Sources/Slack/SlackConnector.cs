using System.Text.Json;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// A person's Slack, read with their own user token, as signals:
/// <list type="bullet">
/// <item>DMs and group DMs whose latest messages are from someone else, with no reply from the person after them (message awaiting reply).</item>
/// <item>@mentions of the person, or of a user group they are in, in channels they are in, with no reply from them in that thread after (mention).</item>
/// <item>Their own Slack reminders, due at the reminder's time (action item).</item>
/// </list>
/// When the person replies (or completes the reminder), the same signal comes back resolved in the source and Kept
/// suggests done. Only a short snippet and metadata leave Slack; no history is stored. Incremental by
/// <see cref="SlackCursor"/>; a rate limit ends the pull early and the next one resumes.
/// </summary>
public sealed class SlackConnector(ISlackClient slack, KeptDbContext db, TimeProvider clock, IOptions<SlackOptions> options, ILogger<SlackConnector> log) : ISignalConnector
{
    /// <summary>Mentions re-read a little behind the watermark: search indexes messages a few minutes late.</summary>
    private static readonly TimeSpan SearchLag = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DmLag = TimeSpan.FromMinutes(1);
    private const int MaxOpenChecks = 40;
    private const int MaxSearchPages = 3;
    private const int MaxHistoryPages = 3;
    private const int MaxUserLookups = 60;
    private const int EarlierMessages = 4;

    public string Provider => SignalProviders.Slack;

    private ISlackClient Client => slack;
    private KeptDbContext Db => db;
    private ILogger Log => log;

    public async Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var creds = await SlackCredentials.AccessAsync(pull.Session, slack, clock, ct);
        var settings = await db.SlackSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SlackSettings();
        var cursor = SlackCursor.Parse(pull.Session.Cursor);
        var since = Max(pull.Since, pull.Now.AddDays(-Math.Max(1, options.Value.LookbackDays)));
        var run = new Run(this, creds, settings, pull, since);

        await run.LoadKnownAsync(ct);
        try
        {
            await run.LoadConversationsAsync(ct);
        }
        catch (SlackRateLimitedException e)
        {
            log.LogInformation("Slack sync for {Connection} paused: {Message}", pull.ConnectionId, e.Message);
            return run.Signals;
        }

        cursor = await run.MentionsAsync(cursor, ct);
        cursor = await run.DirectMessagesAsync(cursor, ct);
        await run.RemindersAsync(ct);
        pull.Session.Cursor = cursor.ToJson();
        return run.Signals;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>One pull's state: who the person is, their conversations, names looked up, and what Kept already has.</summary>
    private sealed class Run(SlackConnector owner, SlackCredentials creds, SlackSettings settings, SignalPull pull, DateTimeOffset since)
    {
        private readonly Dictionary<string, SlackUser?> _users = [];
        private readonly Dictionary<string, SlackConversation> _conversations = [];
        private Dictionary<string, IncomingSignal> _known = [];
        private IReadOnlyList<string> _groups = [];
        private int _lookups;

        public List<Signal> Signals { get; } = [];

        private ISlackClient Slack => owner.Client;
        private SlackCall Call => creds.Call;
        private string Self => creds.UserId;
        private SignalActor SelfActor => new(creds.UserName, Handle: "@" + creds.UserName);

        /// <summary>The person's Slack signals Kept already has (recent ones): open ones get re-checked for a reply.</summary>
        public async Task LoadKnownAsync(CancellationToken ct)
        {
            var from = pull.Now.AddDays(-30);
            var rows = await owner.Db.IncomingSignals.AsNoTracking()
                .Where(s => s.ConnectionId == pull.ConnectionId && s.Provider == SignalProviders.Slack && s.OccurredAt >= from)
                .ToListAsync(ct);
            _known = rows.GroupBy(r => r.ExternalId).ToDictionary(g => g.Key, g => g.First());
        }

        public async Task LoadConversationsAsync(CancellationToken ct)
        {
            string? next = null;
            for (var page = 0; page < 20; page++)
            {
                var result = await Slack.ConversationsAsync(Call, next, ct);
                foreach (var c in result.Items)
                {
                    _conversations[c.Id] = c;
                }

                next = result.NextCursor;
                if (next is null)
                {
                    break;
                }
            }
        }

        // ---------- Mentions ----------

        public async Task<SlackCursor> MentionsAsync(SlackCursor cursor, CancellationToken ct)
        {
            var oldest = cursor.MentionsOldest ?? SlackTs.From(since);
            var nextOldest = SlackTs.From(pull.Now - SearchLag);
            try
            {
                _groups = [.. (await Slack.UserGroupsAsync(Call, Self, ct)).Select(g => g.Id)];
                await CheckOpenMentionsAsync(ct);

                var after = SlackTs.Time(oldest).UtcDateTime.Date.AddDays(-1);
                var queries = new List<string> { $"<@{Self}>" };
                queries.AddRange(_groups.Select(g => $"<!subteam^{g}>"));
                foreach (var q in queries)
                {
                    await SearchAsync($"{q} after:{after:yyyy-MM-dd}", oldest, ct);
                }

                return cursor with { MentionsOldest = SlackTs.After(nextOldest, oldest) ? nextOldest : oldest };
            }
            catch (SlackRateLimitedException e)
            {
                owner.Log.LogInformation("Slack mentions for {Connection} paused: {Message}", pull.ConnectionId, e.Message);
                return cursor with { MentionsOldest = oldest };
            }
        }

        private async Task SearchAsync(string query, string oldest, CancellationToken ct)
        {
            for (var page = 1; page <= MaxSearchPages; page++)
            {
                var result = await Slack.SearchAsync(Call, query, page, ct);
                foreach (var match in result.Matches)
                {
                    if (!SlackTs.After(match.Ts, oldest))
                    {
                        return;
                    }

                    await MentionAsync(match, ct);
                }

                if (page >= result.Pages || result.Matches.Count == 0)
                {
                    return;
                }
            }
        }

        private async Task MentionAsync(SlackSearchMatch match, CancellationToken ct)
        {
            var id = $"mention:{match.ChannelId}:{match.Ts}";
            if (_known.ContainsKey(id) || match.User == Self || match.ChannelIsIm || match.ChannelIsMpim)
            {
                // Known ones are re-checked as open signals; DMs are the DM pass's.
                return;
            }

            // In channels the person is in only, never the ones the admin ignores; search also sees channels they left.
            if (!_conversations.TryGetValue(match.ChannelId, out var channel) || channel.IsIm || channel.IsMpim || settings.Ignores(channel.Id, channel.Name ?? match.ChannelName))
            {
                return;
            }

            if (!SlackText.Mentions(match.Text, Self, _groups))
            {
                return;
            }

            var author = match.User is { } u ? await UserAsync(u, ct) : null;
            var bot = match.BotId is not null || match.User is null || author?.IsBot == true;
            if (bot && !settings.CountBots)
            {
                return;
            }

            var threadTs = SlackTs.ThreadOf(match.Permalink) ?? match.Ts;
            if (await RepliedAfterAsync(match.ChannelId, threadTs, match.Ts, ct) is not null)
            {
                // Already answered: nothing waits on the person.
                return;
            }

            var (text, links) = await RenderAsync(match.Text, ct);
            var who = author?.Display ?? match.Username ?? "someone";
            var where = "#" + (channel.Name ?? match.ChannelName ?? "channel");
            var group = !match.Text!.Contains($"<@{Self}", StringComparison.Ordinal);
            Signals.Add(new Signal
            {
                Provider = SignalProviders.Slack,
                Kind = SignalKind.Mention,
                UserId = pull.UserId,
                ConnectionId = pull.ConnectionId,
                ExternalId = id,
                ThreadId = $"{match.ChannelId}:{threadTs}",
                Url = match.Permalink is { Length: > 0 } link ? link : SlackTs.Permalink(creds.Url, match.ChannelId, match.Ts, threadTs),
                Title = group ? $"Group mention by {who} in {where}" : $"Mention by {who} in {where}",
                ActionTitle = $"Reply to {who} in {where}",
                Snippet = SlackText.Clip(text),
                Actor = author?.Actor(settings.CountBots) ?? new SignalActor(who, Handle: match.Username is { } n ? "@" + n : null, Bot: bot && !settings.CountBots),
                Channel = where,
                OccurredAt = SlackTs.Time(match.Ts),
                LastActivityAt = SlackTs.Time(match.Ts),
                RelatedUrls = links,
            });
        }

        /// <summary>Open mentions Kept has: resolved once the person has replied in the thread after the mention.</summary>
        private async Task CheckOpenMentionsAsync(CancellationToken ct)
        {
            var open = _known.Values.Where(s => s.Kind == SignalKind.Mention && !s.ResolvedInSource && s.ThreadId is not null)
                .OrderByDescending(s => s.OccurredAt).Take(MaxOpenChecks).ToList();
            foreach (var row in open)
            {
                var (channel, ts) = Parse(row.ExternalId);
                var threadTs = row.ThreadId!.Split(':').Last();
                if (channel is null || ts is null)
                {
                    continue;
                }

                try
                {
                    if (await RepliedAfterAsync(channel, threadTs, ts, ct) is { } reply)
                    {
                        Signals.Add(Resolved(row, SlackTs.Time(reply)));
                    }
                }
                catch (SlackApiException e) when (e.Error is "channel_not_found" or "thread_not_found" or "not_in_channel")
                {
                    // Gone or left: leave it to the person.
                }
            }
        }

        /// <summary>The ts of the person's first reply in the thread after <paramref name="afterTs"/>, if any.</summary>
        private async Task<string?> RepliedAfterAsync(string channel, string threadTs, string afterTs, CancellationToken ct)
        {
            string? next = null;
            for (var page = 0; page < MaxHistoryPages; page++)
            {
                var replies = await Slack.RepliesAsync(Call, channel, threadTs, afterTs, next, ct);
                if (replies.Items.Where(m => m.User == Self && SlackTs.After(m.Ts, afterTs)).OrderBy(m => SlackTs.Value(m.Ts)).FirstOrDefault() is { } mine)
                {
                    return mine.Ts;
                }

                next = replies.NextCursor;
                if (next is null)
                {
                    break;
                }
            }

            return null;
        }

        // ---------- DMs and group DMs ----------

        public async Task<SlackCursor> DirectMessagesAsync(SlackCursor cursor, CancellationToken ct)
        {
            var oldest = cursor.DmOldest ?? SlackTs.From(since);
            var roundStart = cursor.DmRoundStart ?? SlackTs.From(pull.Now - DmLag);
            var dms = _conversations.Values.Where(c => (c.IsIm || c.IsMpim) && !c.UserDeleted && c.UserId != "USLACKBOT")
                .Where(c => cursor.DmAfter is null || string.CompareOrdinal(c.Id, cursor.DmAfter) > 0)
                .OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
            var open = _known.Values.Where(s => s.Kind == SignalKind.MessageAwaitingReply && !s.ResolvedInSource)
                .GroupBy(s => Parse(s.ExternalId).Channel ?? "").ToDictionary(g => g.Key, g => g.OrderBy(s => s.OccurredAt).First());

            string? after = cursor.DmAfter;
            try
            {
                foreach (var dm in dms)
                {
                    await DirectMessageAsync(dm, oldest, open.GetValueOrDefault(dm.Id), ct);
                    after = dm.Id;
                }
            }
            catch (SlackRateLimitedException e)
            {
                owner.Log.LogInformation("Slack DMs for {Connection} paused after {After}: {Message}", pull.ConnectionId, after, e.Message);
                return cursor with { DmRoundStart = roundStart, DmAfter = after };
            }

            // The round is done: the next one reads what came after it started.
            return cursor with { DmOldest = roundStart, DmRoundStart = null, DmAfter = null };
        }

        private async Task DirectMessageAsync(SlackConversation dm, string oldest, IncomingSignal? open, CancellationToken ct)
        {
            var openTs = open is null ? null : Parse(open.ExternalId).Ts;
            var from = openTs is not null && !SlackTs.After(openTs, oldest) ? SlackTs.From(SlackTs.Time(openTs).AddMilliseconds(-1)) : oldest;

            var messages = new List<SlackMessage>();
            string? next = null;
            for (var page = 0; page < MaxHistoryPages; page++)
            {
                SlackPage<SlackMessage> result;
                try
                {
                    result = await Slack.HistoryAsync(Call, dm.Id, from, next, ct);
                }
                catch (SlackApiException e) when (e.Error is "channel_not_found" or "not_in_channel")
                {
                    return;
                }

                messages.AddRange(result.Items);
                next = result.NextCursor;
                if (next is null)
                {
                    break;
                }
            }

            var talk = messages.Where(m => m.Subtype is null or "thread_broadcast" or "file_share" or "bot_message" or "me_message")
                .Where(m => SlackTs.After(m.Ts, from))
                .OrderBy(m => SlackTs.Value(m.Ts)).ToList();
            if (talk.Count == 0)
            {
                return;
            }

            var lastSelf = talk.LastOrDefault(m => m.User == Self);
            var unanswered = new List<SlackMessage>();
            foreach (var m in talk.SkipWhile(m => lastSelf is not null && SlackTs.Compare(m.Ts, lastSelf.Ts) <= 0))
            {
                if (m.User == Self || (m.ReplyUsers?.Contains(Self) ?? false))
                {
                    // Answered in its thread.
                    continue;
                }

                var author = m.User is { } u ? await UserAsync(u, ct) : null;
                if ((m.IsBot || author?.IsBot == true) && !settings.CountBots)
                {
                    continue;
                }

                unanswered.Add(m);
            }

            if (open is not null && openTs is not null)
            {
                var answered = lastSelf is not null && SlackTs.After(lastSelf.Ts, openTs)
                               || talk.Any(m => m.Ts == openTs && (m.ReplyUsers?.Contains(Self) ?? false));
                if (answered)
                {
                    Signals.Add(Resolved(open, lastSelf is not null ? SlackTs.Time(lastSelf.Ts) : pull.Now));
                }
                else if (unanswered.Count > 0)
                {
                    // Still waiting: the same signal, with the latest message as its snippet.
                    Signals.Add(await DmSignalAsync(dm, open.ExternalId, openTs, unanswered, ct));
                    return;
                }
                else
                {
                    return;
                }
            }

            if (unanswered.Count > 0)
            {
                var first = unanswered[0].Ts;
                var earlier = await EarlierAsync(dm, talk, first, unanswered[^1].Ts, ct);
                Signals.Add(await DmSignalAsync(dm, $"dm:{dm.Id}:{first}", first, unanswered, ct, earlier));
            }
        }

        /// <summary>
        /// The few messages before the latest one, as "Name: text" lines for the AI: a "yes" after the person's own reply
        /// reads as the end of the exchange, not a new ask. From this pull's messages, else one short history read.
        /// </summary>
        private async Task<IReadOnlyList<string>> EarlierAsync(SlackConversation dm, IReadOnlyList<SlackMessage> talk, string firstTs, string latestTs, CancellationToken ct)
        {
            var earlier = talk.Where(m => SlackTs.After(latestTs, m.Ts)).TakeLast(EarlierMessages).ToList();
            if (earlier.Count < EarlierMessages && !talk.Any(m => SlackTs.After(firstTs, m.Ts)))
            {
                try
                {
                    var before = await Slack.BeforeAsync(Call, dm.Id, firstTs, EarlierMessages - earlier.Count, ct);
                    earlier.InsertRange(0, before.Where(m => m.Subtype is null or "thread_broadcast" or "file_share" or "me_message").OrderBy(m => SlackTs.Value(m.Ts)));
                }
                catch (SlackApiException)
                {
                    // Context is nice to have: the AI still reads the message itself. A rate limit pauses the round as any read does.
                }
            }

            var lines = new List<string>();
            foreach (var m in earlier)
            {
                var who = m.User == Self ? "You" : m.User is { } u ? (await UserAsync(u, ct))?.Display ?? "someone" : "someone";
                lines.Add($"{who}: {SlackText.Clip((await RenderAsync(m.Text, ct)).Text, 200)}");
            }

            return lines;
        }

        private async Task<Signal> DmSignalAsync(SlackConversation dm, string externalId, string firstTs, IReadOnlyList<SlackMessage> unanswered, CancellationToken ct,
            IReadOnlyList<string>? earlier = null)
        {
            var latest = unanswered[^1];
            var author = latest.User is { } u ? await UserAsync(u, ct) : null;
            var who = author?.Display ?? "someone";
            var (text, _) = await RenderAsync(latest.Text, ct);
            var links = new List<string>();
            foreach (var m in unanswered.TakeLast(10))
            {
                links.AddRange((await RenderAsync(m.Text, ct)).Links);
            }

            string title, channel;
            if (dm.IsIm)
            {
                title = $"DM from {who}";
                channel = author is null ? "DM" : "@" + author.Name;
            }
            else
            {
                var names = new List<string>();
                foreach (var m in unanswered.Where(m => m.User is not null).Select(m => m.User!).Distinct().Take(3))
                {
                    if (await UserAsync(m, ct) is { } person)
                    {
                        names.Add(person.Display);
                    }
                }

                title = $"Group DM · {string.Join(", ", names.DefaultIfEmpty(who))}";
                channel = "Group DM";
            }

            return new Signal
            {
                Provider = SignalProviders.Slack,
                Kind = SignalKind.MessageAwaitingReply,
                UserId = pull.UserId,
                ConnectionId = pull.ConnectionId,
                ExternalId = externalId,
                ThreadId = $"{dm.Id}:{firstTs}",
                Url = SlackTs.Permalink(creds.Url, dm.Id, firstTs),
                Title = title,
                ActionTitle = $"Reply to {who}",
                Snippet = SlackText.Clip(text),
                Actor = author?.Actor(settings.CountBots) ?? new SignalActor(who, Bot: latest.IsBot && !settings.CountBots),
                Channel = channel,
                OccurredAt = SlackTs.Time(firstTs),
                LastActivityAt = SlackTs.Time(latest.Ts),
                RelatedUrls = [.. links.Distinct().Take(20)],
                Earlier = earlier ?? [],
            };
        }

        // ---------- Reminders ----------

        public async Task RemindersAsync(CancellationToken ct)
        {
            if (!settings.Reminders)
            {
                return;
            }

            IReadOnlyList<SlackReminder> reminders;
            try
            {
                reminders = await Slack.RemindersAsync(Call, ct);
            }
            catch (SlackRateLimitedException)
            {
                return;
            }

            var mine = reminders.Where(r => (r.User ?? Self) == Self && !r.Recurring).ToDictionary(r => r.Id);
            foreach (var r in mine.Values.Where(r => r.CompleteTs == 0))
            {
                var id = $"reminder:{r.Id}";
                var (text, links) = await RenderAsync(r.Text, ct);
                var slackLink = links.FirstOrDefault(l => l.Contains(".slack.com/archives/", StringComparison.OrdinalIgnoreCase));
                Signals.Add(new Signal
                {
                    Provider = SignalProviders.Slack,
                    Kind = SignalKind.ActionItem,
                    UserId = pull.UserId,
                    ConnectionId = pull.ConnectionId,
                    ExternalId = id,
                    ThreadId = id,
                    Url = slackLink,
                    Title = "Reminder: " + SlackText.Clip(text, 120),
                    ActionTitle = SlackText.Clip(text, 120),
                    Snippet = SlackText.Clip(text),
                    Channel = "Slack reminders",
                    OccurredAt = _known.TryGetValue(id, out var row) ? row.OccurredAt : pull.Now,
                    DueAt = r.Time > 0 ? DateTimeOffset.FromUnixTimeSeconds(r.Time) : null,
                    RelatedUrls = links,
                });
            }

            // Completed or deleted in Slack: done in the source.
            foreach (var row in _known.Values.Where(s => s.Kind == SignalKind.ActionItem && !s.ResolvedInSource && s.ExternalId.StartsWith("reminder:", StringComparison.Ordinal)))
            {
                var reminder = mine.GetValueOrDefault(row.ExternalId["reminder:".Length..]);
                if (reminder is null || reminder.CompleteTs > 0)
                {
                    Signals.Add(Resolved(row, reminder is { CompleteTs: > 0 } done ? DateTimeOffset.FromUnixTimeSeconds(done.CompleteTs) : pull.Now));
                }
            }
        }

        // ---------- Helpers ----------

        private Signal Resolved(IncomingSignal row, DateTimeOffset at) => new()
        {
            Provider = row.Provider,
            Kind = row.Kind,
            UserId = row.UserId,
            ConnectionId = row.ConnectionId,
            ExternalId = row.ExternalId,
            ThreadId = row.ThreadId,
            Url = row.Url,
            Title = row.Title,
            ActionTitle = row.ActionTitle,
            Snippet = row.Snippet,
            Actor = row.ActorName is null && row.ActorKey is null ? null : new SignalActor(row.ActorName, Handle: row.ActorKey, Bot: row.ActorBot),
            Channel = row.Channel,
            OccurredAt = row.OccurredAt,
            LastActivityAt = row.LastActivityAt,
            DueAt = row.DueAt,
            Urgency = row.Urgency,
            RelatedUrls = row.RelatedUrls,
            Hints = row.HintsJson is { } json ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [] : new Dictionary<string, string>(),
            ResolvedInSource = true,
            ResolvedAt = at,
            ResolvedBy = SelfActor,
        };

        private async Task<SlackUser?> UserAsync(string id, CancellationToken ct)
        {
            if (_users.TryGetValue(id, out var cached))
            {
                return cached;
            }

            if (_lookups >= MaxUserLookups)
            {
                return null;
            }

            _lookups++;
            try
            {
                return _users[id] = await Slack.UserAsync(Call, id, ct);
            }
            catch (SlackRateLimitedException)
            {
                // Names are nice to have: carry on without.
                _lookups = MaxUserLookups;
                return _users[id] = null;
            }
        }

        private async Task<(string Text, IReadOnlyList<string> Links)> RenderAsync(string? raw, CancellationToken ct)
        {
            foreach (var id in SlackText.MentionedUsers(raw).Distinct().Take(10))
            {
                await UserAsync(id, ct);
            }

            return SlackText.Render(raw, id => _users.GetValueOrDefault(id)?.Display);
        }

        /// <summary>"dm:C1:1732.1" / "mention:C1:1732.1" → (C1, 1732.1).</summary>
        private static (string? Channel, string? Ts) Parse(string externalId)
        {
            var parts = externalId.Split(':');
            return parts.Length == 3 ? (parts[1], parts[2]) : (null, null);
        }
    }
}
