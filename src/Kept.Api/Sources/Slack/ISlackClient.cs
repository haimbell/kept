using Kept.Core.Intake;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// The Slack Web API methods Kept calls, all read-only, all with the person's own user token. The HTTP
/// implementation talks to Slack (tier pacing, Retry-After); tests use a fake, so no test ever calls Slack.
/// </summary>
public interface ISlackClient
{
    string AuthorizeUrl(string state, IReadOnlyCollection<string> userScopes, string redirectUri, string? teamId);

    /// <summary>oauth.v2.access with the code: the person's user token.</summary>
    Task<SlackToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);

    /// <summary>oauth.v2.access with a refresh token, for workspaces that turned on token rotation.</summary>
    Task<SlackToken> RefreshAsync(string refreshToken, CancellationToken ct);

    /// <summary>auth.test: who the token is, and the workspace's URL (for deep links).</summary>
    Task<SlackIdentity> AuthTestAsync(string token, CancellationToken ct);

    /// <summary>auth.revoke: the token stops working. Called on disconnect.</summary>
    Task RevokeAsync(string token, CancellationToken ct);

    /// <summary>users.conversations: the channels, DMs and group DMs the person is in (one page).</summary>
    Task<SlackPage<SlackConversation>> ConversationsAsync(SlackCall call, string? cursor, CancellationToken ct);

    /// <summary>conversations.history after <paramref name="oldest"/> (exclusive), newest first (one page).</summary>
    Task<SlackPage<SlackMessage>> HistoryAsync(SlackCall call, string channel, string? oldest, string? cursor, CancellationToken ct);

    /// <summary>conversations.history: the last <paramref name="limit"/> messages before <paramref name="latest"/> (exclusive), newest first.</summary>
    Task<IReadOnlyList<SlackMessage>> BeforeAsync(SlackCall call, string channel, string latest, int limit, CancellationToken ct);

    /// <summary>conversations.info: the ts of the last message the person read in the conversation, if Slack says.</summary>
    Task<string?> LastReadAsync(SlackCall call, string channel, CancellationToken ct);

    /// <summary>conversations.replies of a thread after <paramref name="oldest"/> (the parent is included by Slack).</summary>
    Task<SlackPage<SlackMessage>> RepliesAsync(SlackCall call, string channel, string threadTs, string? oldest, string? cursor, CancellationToken ct);

    /// <summary>search.messages, newest first (one page; <paramref name="page"/> starts at 1).</summary>
    Task<SlackSearchPage> SearchAsync(SlackCall call, string query, int page, CancellationToken ct);

    /// <summary>users.info.</summary>
    Task<SlackUser?> UserAsync(SlackCall call, string userId, CancellationToken ct);

    /// <summary>The ids of the user groups (@sales-team) the person belongs to (usergroups.list with users). Empty on plans without groups.</summary>
    Task<IReadOnlyList<SlackUserGroup>> UserGroupsAsync(SlackCall call, string userId, CancellationToken ct);

    /// <summary>reminders.list: the person's own reminders.</summary>
    Task<IReadOnlyList<SlackReminder>> RemindersAsync(SlackCall call, CancellationToken ct);
}

/// <summary>Who calls: the token and the workspace (Slack's rate limits are per workspace and method).</summary>
public sealed record SlackCall(string Token, string TeamId);

/// <param name="RefreshToken">Only when the app has token rotation on; then the token expires.</param>
public sealed record SlackToken(string AccessToken, string UserId, string TeamId, string? TeamName, string Scope, string? RefreshToken, int? ExpiresInSeconds);

/// <param name="Url">"https://halden.slack.com/".</param>
public sealed record SlackIdentity(string UserId, string TeamId, string Team, string User, string Url);

public sealed record SlackPage<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <param name="UserId">The other person, for a DM.</param>
/// <param name="Created">Unix seconds when the conversation was opened (0: unknown).</param>
public sealed record SlackConversation(string Id, string? Name, bool IsIm, bool IsMpim, bool IsPrivate, string? UserId = null, bool UserDeleted = false, long Created = 0);

/// <param name="ReplyUsers">Who replied in the message's thread (Slack gives it on thread parents).</param>
public sealed record SlackMessage(
    string Ts,
    string? User,
    string? Text,
    string? ThreadTs = null,
    string? BotId = null,
    string? Subtype = null,
    IReadOnlyList<string>? ReplyUsers = null,
    string? LatestReply = null)
{
    public bool IsBot => BotId is not null || Subtype == "bot_message";
}

public sealed record SlackSearchMatch(string ChannelId, string? ChannelName, bool ChannelIsIm, bool ChannelIsMpim, string Ts, string? User, string? Username, string? Text, string? Permalink, string? BotId = null);

public sealed record SlackSearchPage(IReadOnlyList<SlackSearchMatch> Matches, int Page, int Pages);

public sealed record SlackUser(string Id, string Name, string? RealName, string? DisplayName, bool IsBot, bool Deleted)
{
    public string Display => DisplayName is { Length: > 0 } d ? d : RealName is { Length: > 0 } r ? r : Name;

    public SignalActor Actor(bool countBots) => new(Display, Handle: "@" + Name, Bot: IsBot && !countBots);
}

public sealed record SlackUserGroup(string Id, string Handle);

/// <param name="Time">Unix seconds of the next time it fires.</param>
/// <param name="CompleteTs">0 while open.</param>
public sealed record SlackReminder(string Id, string? User, string Text, long Time, long CompleteTs, bool Recurring);

/// <summary>Slack refused the token (revoked, expired, a scope removed): the person must reconnect.</summary>
public sealed class SlackAuthException(string error) : ConnectorAuthException($"Slack refused the token ({error}).")
{
    public string Error { get; } = error;
}

/// <summary>
/// Slack asked Kept to slow down for longer than one sync may wait, or the sync used its share of the workspace's
/// rate limit: stop and resume on the next pass.
/// </summary>
public sealed class SlackRateLimitedException(string method, TimeSpan retryAfter, string? message = null)
    : Exception(message ?? $"Slack rate limit on {method}; retry after {retryAfter.TotalSeconds:0}s.")
{
    public string Method { get; } = method;
    public TimeSpan RetryAfter { get; } = retryAfter;
}

/// <summary>Any other Slack error ("channel_not_found", "not_in_channel"…).</summary>
public sealed class SlackApiException(string method, string error) : Exception($"Slack {method} failed: {error}.")
{
    public string Method { get; } = method;
    public string Error { get; } = error;
}

/// <summary>The user-token scopes Kept asks for: read-only, and only what the three signal kinds need.</summary>
public static class SlackScopes
{
    /// <summary>Mentions of the person or their groups, across the channels they can see.</summary>
    public const string SearchRead = "search:read";

    /// <summary>Which channels, private channels, DMs and group DMs the person is in.</summary>
    public const string ChannelsRead = "channels:read";
    public const string GroupsRead = "groups:read";
    public const string ImRead = "im:read";
    public const string MpimRead = "mpim:read";

    /// <summary>DMs and group DMs awaiting a reply, and whether the person replied in a mention's thread.</summary>
    public const string ChannelsHistory = "channels:history";
    public const string GroupsHistory = "groups:history";
    public const string ImHistory = "im:history";
    public const string MpimHistory = "mpim:history";

    /// <summary>Names for the people in a signal, and whether a sender is a bot.</summary>
    public const string UsersRead = "users:read";

    /// <summary>Which user groups (@sales-team) the person is in, so a group mention counts.</summary>
    public const string UserGroupsRead = "usergroups:read";

    /// <summary>The person's own reminders.</summary>
    public const string RemindersRead = "reminders:read";

    public static readonly IReadOnlyList<string> All =
    [
        SearchRead, ChannelsRead, GroupsRead, ImRead, MpimRead, ChannelsHistory, GroupsHistory, ImHistory, MpimHistory, UsersRead, UserGroupsRead, RemindersRead,
    ];

    /// <summary>Without these Kept can't see DMs or mentions at all; the rest degrade gracefully.</summary>
    public static readonly IReadOnlyList<string> Required = [SearchRead, ImRead, ImHistory, UsersRead, ChannelsRead, ChannelsHistory];
}
