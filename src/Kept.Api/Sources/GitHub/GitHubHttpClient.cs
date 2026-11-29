using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// GitHub over HTTPS: github.com for the user authorization, api.github.com (REST, version 2022-11-28) for the rest.
/// GET only on content. A rate limit (429, or 403 with no requests left) throws <see cref="GitHubRateLimitedException"/>
/// so the sync stops and resumes from the same cursor.
/// </summary>
public sealed class GitHubHttpClient(HttpClient http) : IGitHubClient
{
    private const string Api = "https://api.github.com";
    private const string AuthorizeEndpoint = "https://github.com/login/oauth/authorize";
    private const string TokenEndpoint = "https://github.com/login/oauth/access_token";

    public async Task<GitHubAppRegistration> ConvertManifestAsync(string code, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, $"{Api}/app-manifests/{Uri.EscapeDataString(code)}/conversions", null);
        using var doc = await SendAsync(request, ct) ?? throw new GitHubApiException("GitHub returned no App.");
        var r = doc.RootElement;
        return new GitHubAppRegistration(
            GitHubJson.Long(r, "id") ?? throw new GitHubApiException("The App has no id."),
            GitHubJson.Str(r, "slug") ?? throw new GitHubApiException("The App has no slug."),
            GitHubJson.Str(r, "name") ?? "",
            GitHubJson.Str(r, "client_id") ?? throw new GitHubApiException("The App has no client id."),
            GitHubJson.Str(r, "client_secret") ?? throw new GitHubApiException("The App has no client secret."),
            GitHubJson.Str(r, "webhook_secret"),
            GitHubJson.Str(r, "pem") ?? throw new GitHubApiException("The App has no private key."),
            GitHubJson.Obj(r, "owner") is { } owner ? GitHubJson.Str(owner, "login") : null,
            GitHubJson.Str(r, "html_url"));
    }

    public string AuthorizeUrl(string clientId, string state, string redirectUri) =>
        $"{AuthorizeEndpoint}?client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&state={Uri.EscapeDataString(state)}&allow_signup=false";

    public Task<GitHubToken> ExchangeCodeAsync(GitHubAppCredentials app, string code, string redirectUri, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["client_secret"] = app.ClientSecret,
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
        }, ct);

    public Task<GitHubToken> RefreshAsync(GitHubAppCredentials app, string refreshToken, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["client_secret"] = app.ClientSecret,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        }, ct);

    public async Task RevokeAsync(GitHubAppCredentials app, string accessToken, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Delete, $"{Api}/applications/{Uri.EscapeDataString(app.ClientId)}/grant", null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{app.ClientId}:{app.ClientSecret}")));
        request.Content = JsonContent.Create(new { access_token = accessToken });
        using var response = await http.SendAsync(request, ct);
        // 404/422: already gone. Anything else is best effort too; the connection goes either way.
    }

    public async Task<GitHubUser> MeAsync(string accessToken, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}/user", accessToken, ct) ?? throw new GitHubAuthException("No GitHub account.");
        return GitHubJson.User(doc.RootElement) ?? throw new GitHubAuthException("No GitHub login.");
    }

    public async Task<IReadOnlyList<GitHubInstallationInfo>> InstallationsAsync(string appJwt, CancellationToken ct)
    {
        var all = new List<GitHubInstallationInfo>();
        for (var page = 1; page <= 10; page++)
        {
            using var doc = await GetAsync($"{Api}/app/installations?per_page=100&page={page}", appJwt, ct);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) break;
            var batch = doc.RootElement.EnumerateArray().Select(GitHubJson.Installation).OfType<GitHubInstallationInfo>().ToList();
            all.AddRange(batch);
            if (batch.Count < 100) break;
        }

        return all;
    }

    public async Task<GitHubInstallationInfo?> InstallationAsync(string appJwt, long installationId, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}/app/installations/{installationId}", appJwt, ct);
        return doc is null ? null : GitHubJson.Installation(doc.RootElement);
    }

    public async Task<IReadOnlyList<string>> InstallationRepositoriesAsync(string appJwt, long installationId, CancellationToken ct)
    {
        using var tokenRequest = Request(HttpMethod.Post, $"{Api}/app/installations/{installationId}/access_tokens", appJwt);
        // Read-only and as narrow as it gets: metadata is all listing repositories needs.
        tokenRequest.Content = JsonContent.Create(new { permissions = new { metadata = "read" } });
        using var tokenDoc = await SendAsync(tokenRequest, ct) ?? throw new GitHubApiException("No installation token.");
        var token = GitHubJson.Str(tokenDoc.RootElement, "token") ?? throw new GitHubApiException("No installation token.");

        var repos = new List<string>();
        for (var page = 1; page <= 20; page++)
        {
            using var doc = await GetAsync($"{Api}/installation/repositories?per_page=100&page={page}", token, ct);
            if (doc is null) break;
            var batch = GitHubJson.Arr(doc.RootElement, "repositories").Select(r => GitHubJson.Str(r, "full_name")?.ToLowerInvariant()).OfType<string>().ToList();
            repos.AddRange(batch);
            if (batch.Count < 100) break;
        }

        return repos;
    }

    public async Task<GitHubSearchPage> SearchAsync(string accessToken, string query, int page, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}/search/issues?q={Uri.EscapeDataString(query)}&sort=updated&order=desc&per_page=50&page={page}", accessToken, ct);
        if (doc is null) return new GitHubSearchPage([], false);
        var items = GitHubJson.Arr(doc.RootElement, "items").Select(i => GitHubJson.Issue(i)).OfType<GitHubIssue>().ToList();
        var total = GitHubJson.Long(doc.RootElement, "total_count") ?? 0;
        // Search stops at 1000 results.
        return new GitHubSearchPage(items, items.Count == 50 && page * 50 < Math.Min(total, 1000));
    }

    public async Task<GitHubIssue?> IssueAsync(string accessToken, string repo, int number, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}/repos/{repo}/issues/{number}", accessToken, ct);
        if (doc is null) return null;
        var issue = GitHubJson.Issue(doc.RootElement);
        if (issue is not { PullRequest: true }) return issue;
        // The issue view of a PR has no reviewers and no merged flag: the pull view has both.
        using var pr = await GetAsync($"{Api}/repos/{repo}/pulls/{number}", accessToken, ct);
        return pr is null ? issue : GitHubJson.Issue(pr.RootElement, pullRequest: true) ?? issue;
    }

    public async Task<IReadOnlyList<GitHubReview>> ReviewsAsync(string accessToken, string repo, int number, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api}/repos/{repo}/pulls/{number}/reviews?per_page=100", accessToken, ct);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return [.. doc.RootElement.EnumerateArray().Select(r => new GitHubReview(GitHubJson.User(GitHubJson.Obj(r, "user")), GitHubJson.Str(r, "state") ?? "", GitHubJson.Time(r, "submitted_at")))];
    }

    public async Task<IReadOnlyList<GitHubComment>> CommentsAsync(string accessToken, string repo, int number, DateTimeOffset since, CancellationToken ct)
    {
        var since8601 = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        using var doc = await GetAsync($"{Api}/repos/{repo}/issues/{number}/comments?since={Uri.EscapeDataString(since8601)}&per_page=100", accessToken, ct);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return [.. doc.RootElement.EnumerateArray().Select(GitHubJson.Comment).OfType<GitHubComment>().OrderBy(c => c.CreatedAt)];
    }

    private async Task<GitHubToken> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("Kept");
        using var response = await http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json.Length == 0 ? "{}" : json);
        var r = doc.RootElement;
        // GitHub answers token errors with 200 and an "error" field.
        if (GitHubJson.Str(r, "error") is { } error || GitHubJson.Str(r, "access_token") is not { Length: > 0 })
        {
            throw new GitHubAuthException(GitHubJson.Str(r, "error") ?? $"GitHub token endpoint answered {(int)response.StatusCode}.");
        }

        return new GitHubToken(
            GitHubJson.Str(r, "access_token")!,
            GitHubJson.Str(r, "refresh_token"),
            GitHubJson.Long(r, "expires_in") is { } e ? (int)e : null,
            GitHubJson.Long(r, "refresh_token_expires_in") is { } re ? (int)re : null);
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, string? bearer)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.ParseAdd("Kept");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return request;
    }

    private async Task<JsonDocument?> GetAsync(string url, string bearer, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, url, bearer);
        return await SendAsync(request, ct);
    }

    /// <summary>The JSON answer; null on 404 (gone, or not visible to this token).</summary>
    private async Task<JsonDocument?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode == HttpStatusCode.TooManyRequests
            || (response.StatusCode == HttpStatusCode.Forbidden && (response.Headers.RetryAfter is not null
                || (response.Headers.TryGetValues("X-RateLimit-Remaining", out var left) && left.FirstOrDefault() == "0"))))
        {
            var wait = response.Headers.RetryAfter?.Delta
                       ?? (response.Headers.TryGetValues("X-RateLimit-Reset", out var reset) && long.TryParse(reset.FirstOrDefault(), out var at)
                           ? DateTimeOffset.FromUnixTimeSeconds(at) - DateTimeOffset.UtcNow
                           : TimeSpan.FromMinutes(1));
            throw new GitHubRateLimitedException(wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new GitHubAuthException("GitHub refused the token.");
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var reason = Reason(body);
            throw new GitHubApiException($"GitHub answered {(int)response.StatusCode} for {request.RequestUri?.AbsolutePath}{(reason is null ? "." : $": {reason}")}", response.StatusCode);
        }

        return body.Length == 0 ? null : JsonDocument.Parse(body);
    }

    /// <summary>GitHub's "message", then each "errors[].message" (a 422 puts the useful part there); null when the body has neither.</summary>
    public static string? Reason(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var parts = new List<string>();
            if (GitHubJson.Str(doc.RootElement, "message") is { } message) parts.Add(message.Trim());
            foreach (var e in GitHubJson.Arr(doc.RootElement, "errors"))
            {
                var text = e.ValueKind == JsonValueKind.String ? e.GetString() : GitHubJson.Str(e, "message");
                if (text?.Trim() is { Length: > 0 } t && !parts.Contains(t)) parts.Add(t);
            }

            var reason = string.Join(" ", parts.Where(x => x.Length > 0).Select(x => x.TrimEnd('.') + "."));
            return reason.Length == 0 ? null : reason.Length <= 500 ? reason : reason[..500] + "…";
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
