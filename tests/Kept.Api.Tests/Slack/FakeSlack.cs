using System.Collections.Concurrent;
using Kept.Api.Sources.Slack;

namespace Kept.Api.Tests.Slack;

/// <summary>
/// A Slack workspace in memory behind <see cref="ISlackClient"/>: people, channels, DMs, threads, search, groups and
/// reminders. Tokens are "xoxp-{user}". No test ever calls Slack.
/// </summary>
internal sealed class FakeSlack : ISlackClient
{
    public const string Team = "T0HALDEN";
    public const string TeamUrl = "https://halden.slack.com/";

    /// <summary>The app's clock: messages without a time are posted "now".</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    public ConcurrentDictionary<string, SlackUser> Users { get; } = new();

    /// <summary>Every conversation in the workspace, and who is in it.</summary>
    public ConcurrentDictionary<string, (SlackConversation Conversation, HashSet<string> Members)> Channels { get; } = new();

    public ConcurrentDictionary<string, List<SlackMessage>> Messages { get; } = new();

    /// <summary>The last message read per conversation (conversations.info last_read); none means unread.</summary>
    public ConcurrentDictionary<string, string> LastRead { get; } = new();
    public ConcurrentDictionary<string, List<SlackReminder>> Reminders { get; } = new();
    public List<(SlackUserGroup Group, HashSet<string> Members)> Groups { get; } = [];

    /// <summary>Scopes the next code exchange grants (default: all).</summary>
    public string GrantedScopes { get; set; } = string.Join(',', SlackScopes.All);

    /// <summary>Methods that answer "rate limited" once each, in order.</summary>
    public ConcurrentQueue<string> RateLimitOnce { get; } = new();

    public ConcurrentBag<string> Revoked { get; } = [];
    public ConcurrentQueue<(string Method, string Token, string? Arg, string? Oldest)> Calls { get; } = new();

    /// <summary>Every code exchange issues a new token, "xoxp-{user}-{n}".</summary>
    public static string TokenOf(string user) => "xoxp-" + user + "-";

    private int _issued;

    /// <summary>People whose every token Slack now refuses.</summary>
    public ConcurrentBag<string> RevokedUsers { get; } = [];

    private (string Method, int At)? _limitNth;

    /// <summary>The <paramref name="nth"/> next call to <paramref name="method"/> answers "rate limited".</summary>
    public void LimitNth(string method, int nth) => _limitNth = (method, CallsTo(method) + nth);

    public bool WasRevoked(string user) => Revoked.Any(t => t.StartsWith(TokenOf(user), StringComparison.Ordinal));

    private static string UserOf(string token) =>
        token.StartsWith("xoxp-", StringComparison.Ordinal) ? token[5..].Split('-')[0] : throw new SlackAuthException("invalid_auth");

    public void Person(string id, string name, string real, bool bot = false) => Users[id] = new SlackUser(id, name, real, null, bot, false);

    public void Channel(string id, string name, params string[] members) =>
        Channels[id] = (new SlackConversation(id, name, false, false, false), [.. members]);

    public void Dm(string id, string me, string other) =>
        Channels[id] = (new SlackConversation(id, null, true, false, false, other), [me, other]);

    public void GroupDm(string id, params string[] members) =>
        Channels[id] = (new SlackConversation(id, "mpdm-" + string.Join("--", members), false, true, true), [.. members]);

    /// <summary>Posts a message (a thread reply when <paramref name="threadTs"/> is set) at <paramref name="at"/>; returns its ts.</summary>
    public string Post(string channel, string? user, string text, DateTimeOffset? at = null, string? threadTs = null, string? botId = null)
    {
        var ts = SlackTs.From(at ?? Now());
        // Distinct ts even when posted at the same instant.
        while (Messages.GetOrAdd(channel, _ => []).Any(m => m.Ts == ts))
        {
            ts = (SlackTs.Value(ts) + 0.000001m).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture);
        }

        lock (Messages[channel])
        {
            Messages[channel].Add(new SlackMessage(ts, user, text, threadTs, botId, botId is null ? null : "bot_message"));
        }

        return ts;
    }

    private void Calling(string method, SlackCall? call, string? arg = null, string? oldest = null, string? token = null)
    {
        Calls.Enqueue((method, token ?? call?.Token ?? "", arg, oldest));
        if (RateLimitOnce.TryPeek(out var limited) && limited == method && RateLimitOnce.TryDequeue(out _))
        {
            throw new SlackRateLimitedException(method, TimeSpan.FromSeconds(60));
        }

        if (_limitNth is { } n && n.Method == method && CallsTo(method) == n.At)
        {
            _limitNth = null;
            throw new SlackRateLimitedException(method, TimeSpan.FromSeconds(60));
        }

        if (call is not null && (Revoked.Contains(call.Token) || RevokedUsers.Contains(UserOf(call.Token))))
        {
            throw new SlackAuthException("token_revoked");
        }
    }

    public int CallsTo(string method) => Calls.Count(c => c.Method == method);

    /// <summary>When set, conversations.history is paced as the real client paces it (per workspace, 30s at most), and refused past that.</summary>
    public SlackRateGate? HistoryGate { get; set; }

    private void Paced(string method)
    {
        if (HistoryGate is { } gate && !gate.TryReserve(Team, method, TimeSpan.FromSeconds(30), out var wait))
        {
            throw new SlackRateLimitedException(method, wait);
        }
    }

    public string AuthorizeUrl(string state, IReadOnlyCollection<string> userScopes, string redirectUri, string? teamId) =>
        $"https://slack.test/oauth/v2/authorize?user_scope={Uri.EscapeDataString(string.Join(',', userScopes))}&state={Uri.EscapeDataString(state)}&redirect_uri={Uri.EscapeDataString(redirectUri)}";

    /// <summary>The code is "code:{slack user}".</summary>
    public Task<SlackToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        Calling("oauth.v2.access", null, code);
        var user = code.StartsWith("code:", StringComparison.Ordinal) ? code[5..] : throw new SlackAuthException("invalid_code");
        return Task.FromResult(new SlackToken(TokenOf(user) + Interlocked.Increment(ref _issued), user, Team, "Halden Group", GrantedScopes, null, null));
    }

    public Task<SlackToken> RefreshAsync(string refreshToken, CancellationToken ct) => throw new SlackAuthException("invalid_refresh_token");

    public Task<SlackIdentity> AuthTestAsync(string token, CancellationToken ct)
    {
        Calling("auth.test", null, token: token);
        var user = UserOf(token);
        return Task.FromResult(new SlackIdentity(user, Team, "Halden Group", Users.TryGetValue(user, out var u) ? u.Name : user, TeamUrl));
    }

    public Task RevokeAsync(string token, CancellationToken ct)
    {
        Calling("auth.revoke", null, token: token);
        Revoked.Add(token);
        return Task.CompletedTask;
    }

    public Task<SlackPage<SlackConversation>> ConversationsAsync(SlackCall call, string? cursor, CancellationToken ct)
    {
        Calling("users.conversations", call);
        var me = UserOf(call.Token);
        return Task.FromResult(new SlackPage<SlackConversation>([.. Channels.Values.Where(c => c.Members.Contains(me)).Select(c => c.Conversation)], null));
    }

    public Task<SlackPage<SlackMessage>> HistoryAsync(SlackCall call, string channel, string? oldest, string? cursor, CancellationToken ct)
    {
        Paced("conversations.history");
        Calling("conversations.history", call, channel, oldest);
        var all = Messages.GetValueOrDefault(channel) ?? [];
        lock (all)
        {
            var top = all.Where(m => m.ThreadTs is null || m.ThreadTs == m.Ts)
                .Where(m => oldest is null || SlackTs.After(m.Ts, oldest))
                .Select(m =>
                {
                    var replies = all.Where(r => r.ThreadTs == m.Ts && r.Ts != m.Ts).ToList();
                    return replies.Count == 0 ? m : m with { ReplyUsers = [.. replies.Select(r => r.User ?? "").Distinct()], LatestReply = replies.Max(r => r.Ts) };
                })
                .OrderByDescending(m => SlackTs.Value(m.Ts)).ToList();
            return Task.FromResult(new SlackPage<SlackMessage>(top, null));
        }
    }

    public Task<IReadOnlyList<SlackMessage>> BeforeAsync(SlackCall call, string channel, string latest, int limit, CancellationToken ct)
    {
        Paced("conversations.history");
        Calling("conversations.history", call, channel);
        var all = Messages.GetValueOrDefault(channel) ?? [];
        lock (all)
        {
            IReadOnlyList<SlackMessage> before = [.. all.Where(m => (m.ThreadTs is null || m.ThreadTs == m.Ts) && SlackTs.After(latest, m.Ts))
                .OrderByDescending(m => SlackTs.Value(m.Ts)).Take(limit)];
            return Task.FromResult(before);
        }
    }

    public Task<string?> LastReadAsync(SlackCall call, string channel, CancellationToken ct)
    {
        Calling("conversations.info", call, channel);
        return Task.FromResult(LastRead.GetValueOrDefault(channel));
    }

    public Task<SlackPage<SlackMessage>> RepliesAsync(SlackCall call, string channel, string threadTs, string? oldest, string? cursor, CancellationToken ct)
    {
        Calling("conversations.replies", call, channel + ":" + threadTs, oldest);
        var all = Messages.GetValueOrDefault(channel) ?? [];
        lock (all)
        {
            // Slack always includes the parent, then the replies after oldest.
            var thread = all.Where(m => m.Ts == threadTs || (m.ThreadTs == threadTs && (oldest is null || SlackTs.After(m.Ts, oldest))))
                .OrderBy(m => SlackTs.Value(m.Ts)).ToList();
            return Task.FromResult(new SlackPage<SlackMessage>(thread, null));
        }
    }

    public Task<SlackSearchPage> SearchAsync(SlackCall call, string query, int page, CancellationToken ct)
    {
        Calling("search.messages", call, query);
        // "<@U1>" also finds "<@U1|maya>", as Slack's search does.
        var token = query.Split(' ')[0].TrimEnd('>');
        var matches = new List<SlackSearchMatch>();
        foreach (var (id, messages) in Messages)
        {
            var c = Channels[id].Conversation;
            lock (messages)
            {
                matches.AddRange(messages.Where(m => m.Text?.Contains(token + ">", StringComparison.Ordinal) == true || m.Text?.Contains(token + "|", StringComparison.Ordinal) == true).Select(m => new SlackSearchMatch(
                    id, c.Name, c.IsIm, c.IsMpim, m.Ts, m.User, m.User is { } u && Users.TryGetValue(u, out var p) ? p.Name : null, m.Text,
                    SlackTs.Permalink(TeamUrl, id, m.Ts, m.ThreadTs), m.BotId)));
            }
        }

        return Task.FromResult(new SlackSearchPage([.. matches.OrderByDescending(m => SlackTs.Value(m.Ts))], 1, 1));
    }

    public Task<SlackUser?> UserAsync(SlackCall call, string userId, CancellationToken ct)
    {
        Calling("users.info", call, userId);
        return Task.FromResult(Users.GetValueOrDefault(userId));
    }

    public Task<IReadOnlyList<SlackUserGroup>> UserGroupsAsync(SlackCall call, string userId, CancellationToken ct)
    {
        Calling("usergroups.list", call);
        return Task.FromResult<IReadOnlyList<SlackUserGroup>>([.. Groups.Where(g => g.Members.Contains(userId)).Select(g => g.Group)]);
    }

    public Task<IReadOnlyList<SlackReminder>> RemindersAsync(SlackCall call, CancellationToken ct)
    {
        Calling("reminders.list", call);
        return Task.FromResult<IReadOnlyList<SlackReminder>>([.. Reminders.GetValueOrDefault(UserOf(call.Token)) ?? []]);
    }
}
