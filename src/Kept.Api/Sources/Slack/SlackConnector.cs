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
/// <item>DMs and group DMs whose latest messages are from someone else, with no reply from the person after them (message awaiting reply),
/// once they have waited the admin's wait (longer while unread); a bare "yes" or "thanks" after the person's own message is not one.</item>
/// <item>@mentions of the person, or of a user group they are in, in channels they are in, with no reply from them in that thread after (mention),
/// after the same wait.</item>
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

    /// <summary>How often the quiet DMs (nothing in the lookback, nothing open) are read again, when no event said one changed.</summary>
    private static readonly TimeSpan QuietSweep = TimeSpan.FromHours(1);

    /// <summary>The busy DMs remembered in the cursor (the column is small); older ones drop to the sweep.</summary>
    private const int MaxActive = 50;

    /// <summary>The fewest conversations.history calls a pull may make, however many people share the workspace.</summary>
    private const int MinHistoryShare = 10;

    public string Provider => SignalProviders.Slack;

    private ISlackClient Client => slack;
    private KeptDbContext Db => db;
    private ILogger Log => log;
    private SlackOptions Options => options.Value;

    public async Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var creds = await SlackCredentials.AccessAsync(pull.Session, slack, clock, ct);
        var settings = await db.SlackSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SlackSettings();
        var cursor = SlackCursor.Parse(pull.Session.Cursor);
        var since = Max(pull.Since, pull.Now.AddDays(-Math.Max(1, options.Value.LookbackDays)));
        var run = new Run(this, creds, settings, pull, since, await HistoryShareAsync(creds.TeamId, ct));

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

    /// <summary>
    /// This pull's share of the workspace's conversations.history limit: Slack's per-minute tier split between the
    /// people connected in the workspace, so one person's long round never leaves the next nothing. Pulls are minutes
    /// apart, so each one's share has mostly freed by the next.
    /// </summary>
    private async Task<int> HistoryShareAsync(string teamId, CancellationToken ct)
    {
        var prefix = teamId + ":";
        var identities = db.ExternalIdentities.Where(i => i.Provider == SignalProviders.Slack && i.ExternalUserId.StartsWith(prefix));
        var people = await db.Connections.CountAsync(c => c.Provider == SignalProviders.Slack && c.Status == ConnectionStatus.Active && !c.IsSample
            && identities.Any(i => i.UserId == c.UserId), ct);
        return Math.Max(MinHistoryShare, SlackRateGate.PerMinute("conversations.history") / Math.Max(1, people));
    }

    /// <summary>One pull's state: who the person is, their conversations, names looked up, and what Kept already has.</summary>
    private sealed class Run(SlackConnector owner, SlackCredentials creds, SlackSettings settings, SignalPull pull, DateTimeOffset since, int historyShare)
    {
        private readonly Dictionary<string, SlackUser?> _users = [];
        private readonly Dictionary<string, SlackConversation> _conversations = [];
        private Dictionary<string, IncomingSignal> _known = [];
        private IReadOnlyList<string> _groups = [];
        private int _lookups;
        private string? _heldMention;
        private int _historyCalls;

        /// <summary>DM id → the latest message's ts read in it this pull.</summary>
        private readonly Dictionary<string, string> _latest = [];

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

                // A mention inside its wait holds the watermark just before it, so the next search reads it again.
                if (_heldMention is { } held && SlackTs.After(nextOldest, held))
                {
                    nextOldest = SlackTs.From(SlackTs.Time(held).AddMilliseconds(-1));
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

            if (await StillWaitingAsync(match.ChannelId, match.Ts, match.Ts, ct))
            {
                if (_heldMention is null || SlackTs.After(_heldMention, match.Ts))
                {
                    _heldMention = match.Ts;
                }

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

        /// <summary>
        /// DMs and group DMs, cheapest news first: the ones an event named, then the round of busy ones (a message in
        /// the lookback, an open signal, inside the wait, or newly opened), then, at most hourly, a sweep of the quiet
        /// rest from where the last sweep started, so nothing is missed when no event comes. Each stops at a rate limit
        /// or this pull's share of it, and the next pull resumes.
        /// </summary>
        public async Task<SlackCursor> DirectMessagesAsync(SlackCursor cursor, CancellationToken ct)
        {
            var oldest = cursor.DmOldest ?? SlackTs.From(since);
            var roundStart = cursor.DmRoundStart ?? SlackTs.From(pull.Now - DmLag);
            var recent = pull.Now.AddDays(-Math.Max(1, owner.Options.LookbackDays));
            var quietFrom = cursor.SweptAt is { } swept && SlackTs.Time(swept) > since ? swept : SlackTs.From(since);
            var dms = _conversations.Values.Where(c => (c.IsIm || c.IsMpim) && !c.UserDeleted && c.UserId != "USLACKBOT")
                .OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
            var open = _known.Values.Where(s => s.Kind == SignalKind.MessageAwaitingReply && !s.ResolvedInSource)
                .GroupBy(s => Parse(s.ExternalId).Channel ?? "").ToDictionary(g => g.Key, g => g.OrderBy(s => s.OccurredAt).First());

            // DMs inside their wait, kept across rounds until they count or get answered (DMs the person left drop out).
            var waiting = (cursor.Waiting ?? new Dictionary<string, string>()).Where(w => _conversations.ContainsKey(w.Key)).ToDictionary(w => w.Key, w => w.Value);
            var active = (cursor.Active ?? new Dictionary<string, string>()).Where(a => _conversations.ContainsKey(a.Key)).ToDictionary(a => a.Key, a => a.Value);
            bool Busy(SlackConversation dm) => open.ContainsKey(dm.Id) || waiting.ContainsKey(dm.Id)
                || (active.TryGetValue(dm.Id, out var latest) && SlackTs.Time(latest) > recent)
                || (dm.Created > 0 && DateTimeOffset.FromUnixTimeSeconds(dm.Created) > recent);

            // Reads one DM, busy ones from the round's oldest, quiet ones from the last sweep's start.
            async Task ReadAsync(SlackConversation dm, bool busy)
            {
                if (await DirectMessageAsync(dm, busy ? oldest : quietFrom, open.GetValueOrDefault(dm.Id), waiting.GetValueOrDefault(dm.Id), ct) is { } first)
                {
                    waiting[dm.Id] = first;
                }
                else
                {
                    waiting.Remove(dm.Id);
                }
            }

            SlackCursor Save(SlackCursor c)
            {
                foreach (var (id, ts) in _latest)
                {
                    active[id] = ts;
                }

                var keep = active.Where(a => SlackTs.Time(a.Value) > recent).OrderByDescending(a => SlackTs.Value(a.Value)).Take(MaxActive)
                    .ToDictionary(a => a.Key, a => a.Value);
                return c with { Waiting = waiting.Count > 0 ? waiting : null, Active = keep.Count > 0 ? keep : null };
            }

            // 1. The DMs an event named: just those, before anything else.
            var done = new HashSet<string>(StringComparer.Ordinal);
            var pending = await owner.Db.Connections.Where(c => c.Id == pull.ConnectionId).Select(c => c.PendingReads).FirstOrDefaultAsync(ct);
            if (!string.IsNullOrEmpty(pending))
            {
                var named = pending.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                try
                {
                    foreach (var dm in dms.Where(d => named.Contains(d.Id)))
                    {
                        await ReadAsync(dm, Busy(dm));
                        done.Add(dm.Id);
                    }
                }
                catch (SlackRateLimitedException e)
                {
                    owner.Log.LogInformation("Slack DMs for {Connection} paused in the DMs events named: {Message}", pull.ConnectionId, e.Message);
                    return Save(cursor);
                }

                await ClearPendingAsync(pending, ct);
            }

            // 2. The round of busy DMs.
            var round = dms.Where(d => !done.Contains(d.Id) && Busy(d)).ToList();
            string? after = cursor.DmAfter;
            try
            {
                foreach (var dm in round.Where(d => cursor.DmAfter is null || string.CompareOrdinal(d.Id, cursor.DmAfter) > 0))
                {
                    await ReadAsync(dm, busy: true);
                    after = dm.Id;
                }
            }
            catch (SlackRateLimitedException e)
            {
                owner.Log.LogInformation("Slack DMs for {Connection} paused after {After}: {Message}", pull.ConnectionId, after, e.Message);
                return Save(cursor with { DmRoundStart = roundStart, DmAfter = after });
            }

            // The round is done: the next one reads what came after it started.
            cursor = cursor with { DmOldest = roundStart, DmRoundStart = null, DmAfter = null };

            // 3. The sweep of the quiet ones, when one is running or due.
            if (cursor.SweepStart is null && cursor.SweptAt is { } last && SlackTs.Time(last) > pull.Now - QuietSweep)
            {
                return Save(cursor);
            }

            var sweepStart = cursor.SweepStart ?? SlackTs.From(pull.Now - DmLag);
            var roundIds = round.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            string? sweptAfter = cursor.SweepAfter;
            try
            {
                foreach (var dm in dms.Where(d => !done.Contains(d.Id) && !roundIds.Contains(d.Id))
                             .Where(d => cursor.SweepAfter is null || string.CompareOrdinal(d.Id, cursor.SweepAfter) > 0))
                {
                    await ReadAsync(dm, busy: false);
                    sweptAfter = dm.Id;
                }
            }
            catch (SlackRateLimitedException e)
            {
                owner.Log.LogInformation("Slack quiet DMs for {Connection} paused after {After}: {Message}", pull.ConnectionId, sweptAfter, e.Message);
                return Save(cursor with { SweepStart = sweepStart, SweepAfter = sweptAfter });
            }

            return Save(cursor with { SweptAt = sweepStart, SweepStart = null, SweepAfter = null });
        }

        /// <summary>Drops the ids this pull read from the connection's pending reads, keeping any an event added meanwhile (they were appended after).</summary>
        private async Task ClearPendingAsync(string read, CancellationToken ct)
        {
            var rest = read.Length + 1;
            await owner.Db.Connections.Where(c => c.Id == pull.ConnectionId && c.PendingReads != null && c.PendingReads.StartsWith(read))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.PendingReads,
                    c => c.PendingReads!.Length <= rest ? null : c.PendingReads.Substring(rest, c.PendingReads.Length - rest)), ct);
        }

        /// <summary>One conversations.history call, within this pull's share of the workspace's limit.</summary>
        private void SpendHistory()
        {
            if (_historyCalls >= historyShare)
            {
                throw new SlackRateLimitedException("conversations.history", TimeSpan.Zero,
                    $"this sync's share of conversations.history ({historyShare} calls) is used; the rest waits for the next sync.");
            }

            _historyCalls++;
        }

        /// <summary>One DM: resolves or refreshes its open signal, or emits a new one. Returns the first unanswered ts when it is still inside its wait.</summary>
        private async Task<string?> DirectMessageAsync(SlackConversation dm, string oldest, IncomingSignal? open, string? held, CancellationToken ct)
        {
            var openTs = open is null ? null : Parse(open.ExternalId).Ts;
            var from = oldest;
            foreach (var ts in new[] { openTs, held })
            {
                if (ts is not null && !SlackTs.After(ts, from))
                {
                    from = SlackTs.From(SlackTs.Time(ts).AddMilliseconds(-1));
                }
            }

            var messages = new List<SlackMessage>();
            string? next = null;
            for (var page = 0; page < MaxHistoryPages; page++)
            {
                SlackPage<SlackMessage> result;
                try
                {
                    SpendHistory();
                    result = await Slack.HistoryAsync(Call, dm.Id, from, next, ct);
                }
                catch (SlackApiException e) when (e.Error is "channel_not_found" or "not_in_channel")
                {
                    return null;
                }

                messages.AddRange(result.Items);
                next = result.NextCursor;
                if (next is null)
                {
                    break;
                }
            }

            if (messages.Count > 0)
            {
                _latest[dm.Id] = messages.MaxBy(m => SlackTs.Value(m.Ts))!.Ts;
            }

            var talk = messages.Where(m => m.Subtype is null or "thread_broadcast" or "file_share" or "bot_message" or "me_message")
                .Where(m => SlackTs.After(m.Ts, from))
                .OrderBy(m => SlackTs.Value(m.Ts)).ToList();
            if (talk.Count == 0)
            {
                return null;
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
                    return null;
                }
                else
                {
                    return null;
                }
            }

            if (unanswered.Count == 0)
            {
                return null;
            }

            var first = unanswered[0].Ts;
            if (unanswered.All(m => SlackText.IsAcknowledgement(m.Text)) && await AfterOwnMessageAsync(dm, lastSelf, first, ct))
            {
                // "yes", "thanks", 👍 after the person's own message: the exchange is over.
                return null;
            }

            if (await StillWaitingAsync(dm.Id, first, unanswered[^1].Ts, ct))
            {
                return first;
            }

            Signals.Add(await DmSignalAsync(dm, $"dm:{dm.Id}:{first}", first, unanswered, ct));
            return null;
        }

        /// <summary>Whether the person's own message came right before <paramref name="firstTs"/>: in this read, else one short history read.</summary>
        private async Task<bool> AfterOwnMessageAsync(SlackConversation dm, SlackMessage? lastSelf, string firstTs, CancellationToken ct)
        {
            if (lastSelf is not null)
            {
                return true;
            }

            try
            {
                SpendHistory();
                var before = await Slack.BeforeAsync(Call, dm.Id, firstTs, 1, ct);
                return before.Count > 0 && before[0].User == Self;
            }
            catch (SlackApiException)
            {
                return false;
            }
        }

        /// <summary>
        /// Whether a new DM or mention is still inside its wait: a person not in Slack yet gets the unread wait, one who read
        /// it the read wait, counted from the first unanswered message. Slack is asked whether it was read only when that decides.
        /// </summary>
        private async Task<bool> StillWaitingAsync(string channel, string firstTs, string latestTs, CancellationToken ct)
        {
            var waited = pull.Now - SlackTs.Time(firstTs);
            var read = TimeSpan.FromMinutes(settings.ReadWaitMinutes);
            var unread = TimeSpan.FromMinutes(settings.UnreadWaitMinutes);
            if (waited >= (read > unread ? read : unread))
            {
                return false;
            }

            if (waited < (read < unread ? read : unread))
            {
                return true;
            }

            bool seen;
            try
            {
                seen = await Slack.LastReadAsync(Call, channel, ct) is { } lastRead && !SlackTs.After(latestTs, lastRead);
            }
            catch (SlackApiException)
            {
                // Unknown: the shorter wait, so nothing is held back for long.
                seen = read < unread;
            }

            return waited < (seen ? read : unread);
        }

        private async Task<Signal> DmSignalAsync(SlackConversation dm, string externalId, string firstTs, IReadOnlyList<SlackMessage> unanswered, CancellationToken ct)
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
