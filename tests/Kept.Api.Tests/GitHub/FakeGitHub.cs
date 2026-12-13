using System.Collections.Concurrent;
using System.Security.Cryptography;
using Kept.Api.Sources.GitHub;

namespace Kept.Api.Tests.GitHub;

/// <summary>
/// GitHub in memory behind <see cref="IGitHubClient"/>: Apps created from manifests, accounts, user tokens
/// ("gho_{login}-{n}"), installations and their repositories, issues, pull requests and comments, and search over
/// them as the token's owner. No test ever calls GitHub.
/// </summary>
internal sealed class FakeGitHub : IGitHubClient
{
    public const long AppId = 990_001;
    public const string Slug = "kept-halden-group";
    public const string WebhookSecret = "whsec-test-github";
    public const string ClientSecret = "github-client-secret-value";
    public const string ClientId = "Iv23liTestClient";

    /// <summary>The App's private key, as the manifest conversion hands it over.</summary>
    public static readonly string Pem = CreatePem();

    private static string CreatePem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportRSAPrivateKeyPem();
    }

    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    public ConcurrentDictionary<string, GitHubUser> Users { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<GitHubIssue> Issues { get; } = [];
    public ConcurrentDictionary<string, List<GitHubComment>> Comments { get; } = new();
    public List<(GitHubInstallationInfo Info, List<string> Repos)> Installed { get; } = [];
    public ConcurrentBag<string> Conversions { get; } = [];
    public ConcurrentBag<string> Revoked { get; } = [];
    public ConcurrentBag<string> Jwts { get; } = [];
    public ConcurrentQueue<string> Searches { get; } = new();

    /// <summary>Searches GitHub answers with a 422 (beyond the ones it always refuses: no is:issue or is:pr).</summary>
    public Func<string, bool> RefuseSearch { get; set; } = _ => false;

    /// <summary>Codes GitHub would accept (the manifest conversion answers once per code).</summary>
    public HashSet<string> ManifestCodes { get; } = ["manifest-code"];

    private int _issued;
    private long _ids = 5_000;

    public GitHubUser Person(long id, string login, string? name = null, bool bot = false) => Users[login] = new GitHubUser(id, login, name, bot);

    public GitHubIssue Add(GitHubIssue issue)
    {
        lock (Issues)
        {
            Issues.RemoveAll(i => i.Thread == issue.Thread);
            Issues.Add(issue);
        }

        return issue;
    }

    public GitHubIssue? Find(string thread)
    {
        lock (Issues) return Issues.FirstOrDefault(i => i.Thread == thread);
    }

    public GitHubComment Comment(GitHubIssue issue, GitHubUser by, string body, DateTimeOffset at)
    {
        var c = new GitHubComment(Interlocked.Increment(ref _ids), $"{issue.Url}#issuecomment-{_ids}", by, body, at);
        Comments.GetOrAdd(issue.Thread, _ => []).Add(c);
        Add(issue with { UpdatedAt = at });
        return c;
    }

    public static GitHubIssue Issue(string repo, int number, string title, GitHubUser author, DateTimeOffset at, bool pr = false,
        GitHubUser[]? assignees = null, GitHubUser[]? reviewers = null, string? body = null) =>
        new(repo, number, title, $"https://github.com/{repo}/{(pr ? "pull" : "issues")}/{number}", pr, false, null, at, at, null, author,
            assignees ?? [], reviewers ?? [], body);

    private GitHubUser Owner(string token)
    {
        if (!token.StartsWith("gho_", StringComparison.Ordinal) || Revoked.Contains(token)) throw new GitHubAuthException("Bad credentials");
        var login = token[4..token.LastIndexOf('-')];
        return Users.TryGetValue(login, out var u) ? u : throw new GitHubAuthException("Bad credentials");
    }

    public Task<GitHubAppRegistration> ConvertManifestAsync(string code, CancellationToken ct)
    {
        Conversions.Add(code);
        if (!ManifestCodes.Remove(code)) throw new GitHubApiException("GitHub answered 404 for the conversion.");
        return Task.FromResult(new GitHubAppRegistration(AppId, Slug, "Kept (Halden Group)", ClientId, ClientSecret, WebhookSecret, Pem, "dana-gh", "https://github.com/apps/" + Slug));
    }

    public string AuthorizeUrl(string clientId, string state, string redirectUri) =>
        $"https://github.com/login/oauth/authorize?client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&state={Uri.EscapeDataString(state)}";

    public Task<GitHubToken> ExchangeCodeAsync(GitHubAppCredentials app, string code, string redirectUri, CancellationToken ct)
    {
        if (app.ClientId != ClientId || app.ClientSecret != ClientSecret) throw new GitHubAuthException("incorrect_client_credentials");
        if (!code.StartsWith("code:", StringComparison.Ordinal)) throw new GitHubAuthException("bad_verification_code");
        var n = Interlocked.Increment(ref _issued);
        return Task.FromResult(new GitHubToken($"gho_{code[5..]}-{n}", $"ghr_{code[5..]}-{n}", 28_800, 15_897_600));
    }

    public Task<GitHubToken> RefreshAsync(GitHubAppCredentials app, string refreshToken, CancellationToken ct)
    {
        var login = refreshToken[4..refreshToken.LastIndexOf('-')];
        var n = Interlocked.Increment(ref _issued);
        return Task.FromResult(new GitHubToken($"gho_{login}-{n}", $"ghr_{login}-{n}", 28_800, 15_897_600));
    }

    public Task RevokeAsync(GitHubAppCredentials app, string accessToken, CancellationToken ct)
    {
        Revoked.Add(accessToken);
        return Task.CompletedTask;
    }

    public Task<GitHubUser> MeAsync(string accessToken, CancellationToken ct) => Task.FromResult(Owner(accessToken));

    private void CheckJwt(string jwt)
    {
        // A real RS256 JWT, issued by the App.
        var parts = jwt.Split('.');
        if (parts.Length != 3) throw new GitHubAuthException("A JSON web token could not be decoded");
        var payload = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Pad(parts[1].Replace('-', '+').Replace('_', '/'))));
        if (!payload.Contains($"\"iss\":\"{AppId}\"", StringComparison.Ordinal)) throw new GitHubAuthException("Wrong issuer");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(Pem);
        var signature = Convert.FromBase64String(Pad(parts[2].Replace('-', '+').Replace('_', '/')));
        if (!rsa.VerifyData(System.Text.Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
        {
            throw new GitHubAuthException("Bad signature");
        }

        Jwts.Add(jwt);
    }

    private static string Pad(string s) => s + new string('=', (4 - s.Length % 4) % 4);

    public Task<IReadOnlyList<GitHubInstallationInfo>> InstallationsAsync(string appJwt, CancellationToken ct)
    {
        CheckJwt(appJwt);
        return Task.FromResult<IReadOnlyList<GitHubInstallationInfo>>([.. Installed.Select(i => i.Info)]);
    }

    public Task<GitHubInstallationInfo?> InstallationAsync(string appJwt, long installationId, CancellationToken ct)
    {
        CheckJwt(appJwt);
        return Task.FromResult(Installed.Select(i => i.Info).FirstOrDefault(i => i.Id == installationId));
    }

    public Task<IReadOnlyList<string>> InstallationRepositoriesAsync(string appJwt, long installationId, CancellationToken ct)
    {
        CheckJwt(appJwt);
        return Task.FromResult<IReadOnlyList<string>>([.. Installed.Where(i => i.Info.Id == installationId).SelectMany(i => i.Repos)]);
    }

    public Task<GitHubSearchPage> SearchAsync(string accessToken, string query, int page, CancellationToken ct)
    {
        var me = Owner(accessToken);
        Searches.Enqueue(query);
        // As GitHub does for an App's user token: issues and pull requests can't be searched together.
        var issuesOnly = query.Contains("is:issue", StringComparison.Ordinal);
        var pullsOnly = query.Contains("is:pr", StringComparison.Ordinal) || query.Contains("is:pull-request", StringComparison.Ordinal);
        if (!issuesOnly && !pullsOnly || RefuseSearch(query))
        {
            throw new GitHubApiException("GitHub answered 422 for /search/issues: Validation Failed. Query must include 'is:issue' or 'is:pull-request'.", System.Net.HttpStatusCode.UnprocessableEntity);
        }

        List<GitHubIssue> all;
        lock (Issues) all = [.. Issues];
        IEnumerable<GitHubIssue> hits = all;
        if (query.Contains("is:open", StringComparison.Ordinal)) hits = hits.Where(i => !i.Closed);
        if (pullsOnly) hits = hits.Where(i => i.PullRequest);
        if (issuesOnly) hits = hits.Where(i => !i.PullRequest);
        if (query.Contains("assignee:@me", StringComparison.Ordinal)) hits = hits.Where(i => i.Assignees.Any(a => a.Id == me.Id));
        if (query.Contains("user-review-requested:@me", StringComparison.Ordinal)) hits = hits.Where(i => i.RequestedReviewers.Any(a => a.Id == me.Id));
        if (query.Contains("mentions:@me", StringComparison.Ordinal))
        {
            hits = hits.Where(i => GitHubText.MentionsLogin(i.Body, me.Login)
                                   || Comments.GetValueOrDefault(i.Thread, []).Any(c => GitHubText.MentionsLogin(c.Body, me.Login)));
        }

        var updated = query.IndexOf("updated:>=", StringComparison.Ordinal);
        if (updated >= 0)
        {
            var since = DateTimeOffset.Parse(query[(updated + 10)..].Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
            hits = hits.Where(i => i.UpdatedAt >= since);
        }

        var list = hits.OrderByDescending(i => i.UpdatedAt).ToList();
        var items = list.Skip((page - 1) * 50).Take(50).ToList();
        return Task.FromResult(new GitHubSearchPage(items, page * 50 < list.Count));
    }

    /// <summary>How many single issues were read (polling's one-by-one checks).</summary>
    public int IssueReads => _issueReads;

    private int _issueReads;

    public Task<GitHubIssue?> IssueAsync(string accessToken, string repo, int number, CancellationToken ct)
    {
        Owner(accessToken);
        Interlocked.Increment(ref _issueReads);
        return Task.FromResult(Find(GitHubIds.Thread(repo, number)));
    }

    /// <summary>Reviews by thread ("owner/repo#42").</summary>
    public ConcurrentDictionary<string, List<GitHubReview>> Reviews { get; } = new();

    public Task<IReadOnlyList<GitHubReview>> ReviewsAsync(string accessToken, string repo, int number, CancellationToken ct)
    {
        Owner(accessToken);
        return Task.FromResult<IReadOnlyList<GitHubReview>>(Reviews.GetValueOrDefault(GitHubIds.Thread(repo, number)) ?? []);
    }

    public Task<IReadOnlyList<GitHubComment>> CommentsAsync(string accessToken, string repo, int number, DateTimeOffset since, CancellationToken ct)
    {
        Owner(accessToken);
        return Task.FromResult<IReadOnlyList<GitHubComment>>([.. Comments.GetValueOrDefault(GitHubIds.Thread(repo, number), []).Where(c => c.CreatedAt >= since).OrderBy(c => c.CreatedAt)]);
    }
}
