using System.Text.Json.Serialization;

namespace Kept.Api.Sources.Confluence;

/// <summary>
/// The Atlassian APIs Kept calls for Confluence Cloud, all read-only, always with the person's own token. The HTTP
/// implementation talks to Atlassian; tests use a fake, so no test ever calls Atlassian.
/// </summary>
public interface IConfluenceClient
{
    string AuthorizeUrl(string state, IReadOnlyCollection<string> scopes, string redirectUri);

    Task<AtlassianToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct);

    /// <summary>Rotating refresh tokens: the answer carries a new refresh token and the old one stops working.</summary>
    Task<AtlassianToken> RefreshAsync(string refreshToken, CancellationToken ct);

    /// <summary>The signed-in Atlassian account (<c>GET api.atlassian.com/me</c>, scope read:me).</summary>
    Task<AtlassianAccount> MeAsync(string accessToken, CancellationToken ct);

    /// <summary>The sites the grant covers (<c>oauth/token/accessible-resources</c>).</summary>
    Task<IReadOnlyList<AtlassianSite>> AccessibleResourcesAsync(string accessToken, CancellationToken ct);

    /// <summary>Inline tasks assigned to the account with this status ("incomplete" or "complete"), a page at a time.</summary>
    Task<ConfluencePage<ConfluenceTask>> TasksAsync(ConfluenceSiteRef site, string accessToken, string assigneeId, string status, string? cursor, CancellationToken ct);

    /// <summary>One inline task; null when it is gone (deleted, or no longer visible to the person).</summary>
    Task<ConfluenceTask?> TaskAsync(ConfluenceSiteRef site, string accessToken, string taskId, CancellationToken ct);

    /// <summary>A page's or blog post's title, owner and link; null when it is gone.</summary>
    Task<ConfluenceDocument?> DocumentAsync(ConfluenceSiteRef site, string accessToken, string id, bool blogPost, CancellationToken ct);

    /// <summary>A person's public name (and email when their profile shows it); null when unknown.</summary>
    Task<ConfluenceUser?> UserAsync(ConfluenceSiteRef site, string accessToken, string accountId, CancellationToken ct);

    /// <summary>Who wrote a comment (for "a reply to your comment"); null when it is gone.</summary>
    Task<string?> CommentAuthorAsync(ConfluenceSiteRef site, string accessToken, string commentId, CancellationToken ct);

    /// <summary>The person's Confluence time zone (IANA id), which CQL dates are read in; null when unknown.</summary>
    Task<string?> TimeZoneAsync(ConfluenceSiteRef site, string accessToken, CancellationToken ct);

    /// <summary>A CQL search (built from <paramref name="query"/>), oldest change first, a page at a time.</summary>
    Task<ConfluencePage<ConfluenceContent>> SearchAsync(ConfluenceSiteRef site, string accessToken, ConfluenceQuery query, int start, CancellationToken ct);
}

public sealed record AtlassianToken(string AccessToken, string? RefreshToken, int ExpiresInSeconds, string Scope);

public sealed record AtlassianAccount(string AccountId, string? Email, string Name);

/// <summary>A site the grant covers: its cloud id, its address ("https://acme.atlassian.net") and the scopes granted on it.</summary>
public sealed record AtlassianSite(string Id, string Url, string Name, IReadOnlyList<string> Scopes)
{
    [JsonIgnore]
    public bool HasConfluence => Scopes.Any(s => s.EndsWith(":confluence", StringComparison.Ordinal));
}

/// <summary>Where the API lives for a site: the cloud id (API base) and the site address (for links people open).</summary>
public sealed record ConfluenceSiteRef(string CloudId, string Url);

public sealed record ConfluencePage<T>(IReadOnlyList<T> Items, string? Next);

public sealed record ConfluenceUser(string AccountId, string? Name, string? Email = null, bool App = false);

/// <summary>An inline task. Body is the task's storage XML (short; used for the snippet only, never stored).</summary>
public sealed record ConfluenceTask(
    string Id,
    string? PageId,
    string? BlogPostId,
    string Status,
    string? Body,
    string? CreatedBy,
    string? AssignedTo,
    string? CompletedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? DueAt,
    DateTimeOffset? CompletedAt)
{
    public bool Complete => string.Equals(Status, "complete", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A page or blog post. WebUi is relative to "{site}/wiki" ("/spaces/ENG/pages/123/Title").</summary>
public sealed record ConfluenceDocument(string Id, string Title, string? WebUi, string? OwnerId, string? SpaceKey);

/// <summary>
/// A search hit: a page, blog post or comment. Body is storage XML, read for mentions and the snippet only and never
/// stored. For a comment: Container is the page it is on, Ancestors its parent comments (root first).
/// </summary>
public sealed record ConfluenceContent(
    string Id,
    string Type,
    string Title,
    string? WebUi,
    string? Body,
    ConfluenceUser? CreatedBy,
    DateTimeOffset CreatedAt,
    ConfluenceUser? ModifiedBy,
    DateTimeOffset ModifiedAt,
    string? ContainerId,
    string? ContainerType,
    IReadOnlyList<string> Ancestors,
    string? SpaceKey)
{
    public bool IsComment => Type == "comment";
}

/// <summary>
/// What to search: content types changed in [From, To), optionally only where the person is mentioned. TimeZone is the
/// person's Confluence time zone, the one CQL reads dates in.
/// </summary>
public sealed record ConfluenceQuery(IReadOnlyList<string> Types, DateTimeOffset From, DateTimeOffset To, bool MentionsMe = false, string? TimeZone = null);

/// <summary>Atlassian refused the token (revoked, expired refresh token, scope removed): the person must reconnect.</summary>
public sealed class AtlassianAuthException(string message) : Exception(message);

/// <summary>Atlassian asked Kept to wait longer than a sync should block; the next run picks up from the same cursor.</summary>
public sealed class AtlassianRateLimitedException(TimeSpan retryAfter) : Exception($"Atlassian rate limit; retry after {retryAfter.TotalSeconds:0}s.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

/// <summary>The granular, read-only scopes Kept asks for, plus offline_access for a refresh token.</summary>
public static class AtlassianScopes
{
    public const string Me = "read:me";
    public const string Offline = "offline_access";
    public const string Page = "read:page:confluence";
    public const string BlogPost = "read:blogpost:confluence";
    public const string Comment = "read:comment:confluence";
    public const string Task = "read:task:confluence";
    public const string User = "read:user:confluence";
    public const string Space = "read:space:confluence";
    public const string ContentDetails = "read:content-details:confluence";
    public const string Search = "search:confluence";

    public static readonly IReadOnlyList<string> All = [Me, Offline, Page, BlogPost, Comment, Task, User, Space, ContentDetails, Search];

    /// <summary>Without these Kept can't do its job; a grant missing one is not stored (offline_access shows as the refresh token).</summary>
    public static readonly IReadOnlyList<string> Required = [Me, Task, Search, ContentDetails];
}
