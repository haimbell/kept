using System.Net;
namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The GitHub APIs Kept calls, all read-only: the App Manifest conversion, the user authorization (OAuth web flow
/// with the App's client id), the App's installations (App JWT), and issue search with the person's own user token.
/// The HTTP implementation talks to GitHub; tests use a fake, so no test ever calls GitHub.
/// </summary>
public interface IGitHubClient
{
    /// <summary><c>POST /app-manifests/{code}/conversions</c>: the App GitHub just created from Kept's manifest, with its secrets.</summary>
    Task<GitHubAppRegistration> ConvertManifestAsync(string code, CancellationToken ct);

    /// <summary>GitHub's user authorization page for the App (a GitHub App asks no scopes: its permissions apply).</summary>
    string AuthorizeUrl(string clientId, string state, string redirectUri);

    Task<GitHubToken> ExchangeCodeAsync(GitHubAppCredentials app, string code, string redirectUri, CancellationToken ct);

    /// <summary>Expiring user tokens (8 hours) come with a refresh token (6 months) that rotates on every refresh.</summary>
    Task<GitHubToken> RefreshAsync(GitHubAppCredentials app, string refreshToken, CancellationToken ct);

    /// <summary><c>DELETE /applications/{client_id}/grant</c>: the person's authorization of the App goes, with every token.</summary>
    Task RevokeAsync(GitHubAppCredentials app, string accessToken, CancellationToken ct);

    /// <summary><c>GET /user</c> with the person's token.</summary>
    Task<GitHubUser> MeAsync(string accessToken, CancellationToken ct);

    /// <summary><c>GET /app/installations</c> with the App JWT.</summary>
    Task<IReadOnlyList<GitHubInstallationInfo>> InstallationsAsync(string appJwt, CancellationToken ct);

    /// <summary><c>GET /app/installations/{id}</c>; null when it isn't this App's.</summary>
    Task<GitHubInstallationInfo?> InstallationAsync(string appJwt, long installationId, CancellationToken ct);

    /// <summary>The repositories one installation covers ("owner/repo"), through a short-lived installation token.</summary>
    Task<IReadOnlyList<string>> InstallationRepositoriesAsync(string appJwt, long installationId, CancellationToken ct);

    /// <summary><c>GET /search/issues</c> with the person's token: issues and pull requests, newest change first.</summary>
    Task<GitHubSearchPage> SearchAsync(string accessToken, string query, int page, CancellationToken ct);

    /// <summary>One issue or pull request (with merged and requested reviewers for a PR); null when it is gone or hidden.</summary>
    Task<GitHubIssue?> IssueAsync(string accessToken, string repo, int number, CancellationToken ct);

    /// <summary>
    /// A pull request's reviews, oldest first (<c>GET /repos/{repo}/pulls/{n}/reviews</c>): for the task panel's review
    /// state. Read live when the person opens the task; never stored.
    /// </summary>
    Task<IReadOnlyList<GitHubReview>> ReviewsAsync(string accessToken, string repo, int number, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<GitHubReview>>([]);

    /// <summary>Issue (and PR conversation) comments since an instant, oldest first.</summary>
    Task<IReadOnlyList<GitHubComment>> CommentsAsync(string accessToken, string repo, int number, DateTimeOffset since, CancellationToken ct);
}

/// <summary>The App credentials a user-token call needs.</summary>
public sealed record GitHubAppCredentials(string ClientId, string ClientSecret);

/// <summary>What the manifest conversion returns, once: the App and its secrets.</summary>
public sealed record GitHubAppRegistration(
    long Id, string Slug, string Name, string ClientId, string ClientSecret, string? WebhookSecret, string Pem, string? OwnerLogin, string? HtmlUrl);

public sealed record GitHubToken(string AccessToken, string? RefreshToken, int? ExpiresInSeconds, int? RefreshExpiresInSeconds);

/// <summary>A GitHub account as payloads show it. Bot = an App or integration account.</summary>
public sealed record GitHubUser(long Id, string Login, string? Name = null, bool Bot = false);

public sealed record GitHubInstallationInfo(long Id, string AccountLogin, string AccountType, string RepositorySelection, bool Suspended);

/// <summary>
/// An issue or pull request. Repo is "owner/repo", lower case. Body only to find a mention; never stored. StateReason:
/// how a closed issue left ("completed", "not_planned", "duplicate"); GitHub leaves it out on older issues and on PRs.
/// </summary>
public sealed record GitHubIssue(
    string Repo,
    int Number,
    string Title,
    string Url,
    bool PullRequest,
    bool Closed,
    DateTimeOffset? MergedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ClosedAt,
    GitHubUser? Author,
    IReadOnlyList<GitHubUser> Assignees,
    IReadOnlyList<GitHubUser> RequestedReviewers,
    string? Body,
    GitHubUser? ClosedBy = null,
    IReadOnlyList<string>? Labels = null,
    string? StateReason = null)
{
    /// <summary>"owner/repo#42": the thread every signal about it shares.</summary>
    public string Thread => GitHubIds.Thread(Repo, Number);

    public bool Merged => MergedAt is not null;

    /// <summary>
    /// Finished work (issue #192): a merged PR, or an issue closed as completed (GitHub's default, so no reason counts
    /// too). Not planned, a duplicate, or a PR closed without merging is not.
    /// </summary>
    public bool Completed => Closed && (Merged || (!PullRequest && StateReason is null or "completed"));
}

/// <summary>A submitted review. State: APPROVED, CHANGES_REQUESTED, COMMENTED, DISMISSED.</summary>
public sealed record GitHubReview(GitHubUser? Author, string State, DateTimeOffset? SubmittedAt);

public sealed record GitHubComment(long Id, string Url, GitHubUser? Author, string? Body, DateTimeOffset CreatedAt);

public sealed record GitHubSearchPage(IReadOnlyList<GitHubIssue> Items, bool HasMore);

/// <summary>The token was refused (revoked, expired, the App uninstalled for the person): reconnect.</summary>
public sealed class GitHubAuthException(string message) : Exception(message);

/// <summary>GitHub answered with an error that isn't about the token. The message carries GitHub's own reason.</summary>
public sealed class GitHubApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>A primary or secondary rate limit: stop and resume from the same cursor.</summary>
public sealed class GitHubRateLimitedException(TimeSpan retryAfter) : Exception($"GitHub rate limit; retry after {retryAfter.TotalSeconds:0}s")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

/// <summary>External and thread id shapes. Stable: changing one would duplicate every stored signal.</summary>
public static class GitHubIds
{
    public const string Assigned = "assigned:";
    public const string Review = "review:";
    public const string Mention = "mention:";

    public static string Thread(string repo, int number) => $"{repo.ToLowerInvariant()}#{number}";

    public static string AssignedId(string thread) => Assigned + thread;

    public static string ReviewId(string thread) => Review + thread;

    /// <summary>The mention in the issue or PR description.</summary>
    public static string BodyMention(string thread) => $"{Mention}{thread}:body";

    /// <summary>A mention in a conversation comment, a review, or a review (diff) comment.</summary>
    public static string CommentMention(string thread, long commentId) => $"{Mention}{thread}:c{commentId}";

    public static string ReviewMention(string thread, long reviewId) => $"{Mention}{thread}:r{reviewId}";

    public static string ReviewCommentMention(string thread, long commentId) => $"{Mention}{thread}:rc{commentId}";

    public static bool IsMentionIn(string externalId, string thread) => externalId.StartsWith($"{Mention}{thread}:", StringComparison.Ordinal);
}
