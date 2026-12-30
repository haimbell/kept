namespace Kept.Api.Sources.Google;

/// <summary>
/// The Google APIs Kept calls, all read-only. The HTTP implementation talks to Google; tests use a fake, so no
/// test ever calls Google.
/// </summary>
public interface IGoogleClient
{
    string AuthorizeUrl(string state, IReadOnlyCollection<string> scopes, string redirectUri, string? loginHint);

    Task<GoogleToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);

    Task<GoogleToken> RefreshAsync(string refreshToken, CancellationToken ct);

    /// <summary>The signed-in Google account's email (OpenID userinfo).</summary>
    Task<string> AccountEmailAsync(string accessToken, CancellationToken ct);

    /// <summary>Primary calendar events. With a sync token only changes come back; an expired token throws <see cref="GoogleSyncTokenExpiredException"/>.</summary>
    Task<GoogleEventsPage> ListEventsAsync(string accessToken, DateTimeOffset? from, DateTimeOffset? to, string? syncToken, string? pageToken, CancellationToken ct);

    /// <summary>Gmail thread ids matching a search ("from:(a.com OR b.com) after:…").</summary>
    Task<GoogleThreadsPage> SearchThreadsAsync(string accessToken, string query, string? pageToken, CancellationToken ct);

    /// <summary>A thread's messages as metadata (headers and snippet; never the body).</summary>
    Task<GoogleThread> GetThreadAsync(string accessToken, string threadId, CancellationToken ct);

    /// <summary>
    /// One message's plain text, at most <paramref name="maxChars"/> characters, read live only when the mailbox owner
    /// opens the task it belongs to, and never stored. Null when the message is gone or has no text part.
    /// </summary>
    Task<string?> GetMessageTextAsync(string accessToken, string messageId, int maxChars, CancellationToken ct) => Task.FromResult<string?>(null);
}

public sealed record GoogleToken(string AccessToken, string? RefreshToken, int ExpiresInSeconds, string Scope);

public sealed record GoogleAttendee(string Email, bool Self, bool Resource);

public sealed record GoogleEvent(
    string Id,
    string Status,
    string? Summary,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? EventType,
    string? Transparency,
    IReadOnlyList<GoogleAttendee> Attendees,
    string? HtmlLink,
    GoogleOrganizer? Organizer = null);

/// <summary>Who organises an event. Self: the owner of the calendar it was read from.</summary>
public sealed record GoogleOrganizer(string Email, bool Self);

public sealed record GoogleEventsPage(IReadOnlyList<GoogleEvent> Items, string? NextPageToken, string? NextSyncToken);

public sealed record GoogleThreadsPage(IReadOnlyList<string> ThreadIds, string? NextPageToken);

public sealed record GoogleMessage(string Id, long InternalDateMs, IReadOnlyList<string> LabelIds, string? Snippet, IReadOnlyDictionary<string, string> Headers);

public sealed record GoogleThread(string Id, IReadOnlyList<GoogleMessage> Messages);

public sealed class GoogleSyncTokenExpiredException() : Exception("The calendar sync token expired; a full sync is needed.");

/// <summary>Google refused the refresh token (revoked or expired): the person must reconnect.</summary>
/// <param name="GrantEnded">Google answered invalid_grant: the grant was revoked or expired (an External app in Testing ends it after 7 days).</param>
public sealed class GoogleAuthException(string message, bool grantEnded = false) : Exception(message)
{
    public bool GrantEnded { get; } = grantEnded;
}

public static class GoogleScopes
{
    public const string OpenId = "openid";
    public const string Email = "email";
    public const string CalendarEvents = "https://www.googleapis.com/auth/calendar.events.readonly";
    public const string GmailRead = "https://www.googleapis.com/auth/gmail.readonly";
}
