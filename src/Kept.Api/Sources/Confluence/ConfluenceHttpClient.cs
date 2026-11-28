using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Confluence;

/// <summary>
/// Atlassian over HTTPS: OAuth 2.0 (3LO) at auth.atlassian.com and Confluence Cloud's REST APIs through
/// api.atlassian.com/ex/confluence/{cloudId}. GET only on content. A 429 is waited out (Retry-After, else
/// exponential) up to <see cref="AtlassianOptions.MaxRetryWaitSeconds"/>; longer than that throws
/// <see cref="AtlassianRateLimitedException"/> so the sync stops and resumes from the same cursor.
/// </summary>
public sealed class ConfluenceHttpClient(HttpClient http, IOptions<AtlassianOptions> options, TimeProvider clock) : IConfluenceClient
{
    private const string AuthEndpoint = "https://auth.atlassian.com/authorize";
    private const string TokenEndpoint = "https://auth.atlassian.com/oauth/token";
    private const string MeEndpoint = "https://api.atlassian.com/me";
    private const string ResourcesEndpoint = "https://api.atlassian.com/oauth/token/accessible-resources";
    private const int MaxAttempts = 4;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, string?> _spaceKeys = [];

    /// <summary>How the client waits between attempts; tests replace it so nothing really sleeps.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = (d, ct) => Task.Delay(d, ct);

    private AtlassianOptions Options => options.Value;

    public string AuthorizeUrl(string state, IReadOnlyCollection<string> scopes, string redirectUri)
    {
        var query = new Dictionary<string, string>
        {
            ["audience"] = "api.atlassian.com",
            ["client_id"] = Options.ClientId ?? "",
            ["scope"] = string.Join(' ', scopes),
            ["redirect_uri"] = redirectUri,
            ["state"] = state,
            ["response_type"] = "code",
            ["prompt"] = "consent",
        };
        return AuthEndpoint + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public Task<AtlassianToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = Options.ClientId ?? "",
            ["client_secret"] = Options.ClientSecret ?? "",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
        }, ct);

    public Task<AtlassianToken> RefreshAsync(string refreshToken, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = Options.ClientId ?? "",
            ["client_secret"] = Options.ClientSecret ?? "",
            ["refresh_token"] = refreshToken,
        }, ct);

    public async Task<AtlassianAccount> MeAsync(string accessToken, CancellationToken ct)
    {
        using var doc = await GetAsync(MeEndpoint, accessToken, ct) ?? throw new AtlassianAuthException("No Atlassian account.");
        var r = doc.RootElement;
        return new AtlassianAccount(Str(r, "account_id") ?? throw new AtlassianAuthException("No Atlassian account id."), Str(r, "email"), Str(r, "name") ?? Str(r, "nickname") ?? "");
    }

    public async Task<IReadOnlyList<AtlassianSite>> AccessibleResourcesAsync(string accessToken, CancellationToken ct)
    {
        using var doc = await GetAsync(ResourcesEndpoint, accessToken, ct);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        return [.. doc.RootElement.EnumerateArray().Select(s => new AtlassianSite(
            Str(s, "id") ?? "",
            Str(s, "url") ?? "",
            Str(s, "name") ?? "",
            s.TryGetProperty("scopes", out var sc) && sc.ValueKind == JsonValueKind.Array ? [.. sc.EnumerateArray().Select(x => x.GetString() ?? "")] : []))
            .Where(s => s.Id.Length > 0)];
    }

    public async Task<ConfluencePage<ConfluenceTask>> TasksAsync(ConfluenceSiteRef site, string accessToken, string assigneeId, string status, string? cursor, CancellationToken ct)
    {
        var url = $"{Api(site)}/wiki/api/v2/tasks?assigned-to={Uri.EscapeDataString(assigneeId)}&status={Uri.EscapeDataString(status)}&body-format=storage&limit=100"
                  + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
        using var doc = await GetAsync(url, accessToken, ct);
        if (doc is null) return new([], null);
        var items = doc.RootElement.TryGetProperty("results", out var list) ? list.EnumerateArray().Select(ParseTask).ToList() : [];
        return new(items, NextCursor(doc.RootElement));
    }

    public async Task<ConfluenceTask?> TaskAsync(ConfluenceSiteRef site, string accessToken, string taskId, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api(site)}/wiki/api/v2/tasks/{Uri.EscapeDataString(taskId)}?body-format=storage", accessToken, ct);
        return doc is null ? null : ParseTask(doc.RootElement);
    }

    public async Task<ConfluenceDocument?> DocumentAsync(ConfluenceSiteRef site, string accessToken, string id, bool blogPost, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api(site)}/wiki/api/v2/{(blogPost ? "blogposts" : "pages")}/{Uri.EscapeDataString(id)}", accessToken, ct);
        if (doc is null) return null;
        var r = doc.RootElement;
        var spaceId = Str(r, "spaceId");
        string? key = null;
        if (spaceId is not null && !_spaceKeys.TryGetValue(spaceId, out key))
        {
            using var space = await GetAsync($"{Api(site)}/wiki/api/v2/spaces/{Uri.EscapeDataString(spaceId)}", accessToken, ct);
            key = space is null ? null : Str(space.RootElement, "key");
            _spaceKeys[spaceId] = key;
        }

        return new ConfluenceDocument(Str(r, "id") ?? id, Str(r, "title") ?? "", Link(r, "webui"), Str(r, "ownerId") ?? Str(r, "authorId"), key);
    }

    public async Task<ConfluenceUser?> UserAsync(ConfluenceSiteRef site, string accessToken, string accountId, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api(site)}/wiki/rest/api/user?accountId={Uri.EscapeDataString(accountId)}", accessToken, ct);
        if (doc is null) return null;
        var r = doc.RootElement;
        return new ConfluenceUser(accountId, Str(r, "displayName") ?? Str(r, "publicName"), Str(r, "email"), Str(r, "accountType") == "app");
    }

    public async Task<string?> CommentAuthorAsync(ConfluenceSiteRef site, string accessToken, string commentId, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api(site)}/wiki/rest/api/content/{Uri.EscapeDataString(commentId)}?expand=history", accessToken, ct);
        return doc is not null && doc.RootElement.TryGetProperty("history", out var h) && h.TryGetProperty("createdBy", out var by) ? Str(by, "accountId") : null;
    }

    public async Task<string?> TimeZoneAsync(ConfluenceSiteRef site, string accessToken, CancellationToken ct)
    {
        using var doc = await GetAsync($"{Api(site)}/wiki/rest/api/user/current", accessToken, ct);
        return doc is null ? null : Str(doc.RootElement, "timeZone");
    }

    public async Task<ConfluencePage<ConfluenceContent>> SearchAsync(ConfluenceSiteRef site, string accessToken, ConfluenceQuery query, int start, CancellationToken ct)
    {
        const string Expand = "content.body.storage,content.history,content.version,content.container,content.ancestors,content.space";
        var url = $"{Api(site)}/wiki/rest/api/search?cql={Uri.EscapeDataString(Cql(query))}&limit=50&start={start}&expand={Expand}";
        using var doc = await GetAsync(url, accessToken, ct);
        if (doc is null) return new([], null);
        var root = doc.RootElement;
        var items = new List<ConfluenceContent>();
        if (root.TryGetProperty("results", out var results))
        {
            foreach (var hit in results.EnumerateArray())
            {
                if (!hit.TryGetProperty("content", out var c) || Str(c, "id") is not { } id) continue;
                var history = c.TryGetProperty("history", out var h) ? h : default;
                var version = c.TryGetProperty("version", out var v) ? v : default;
                var created = Date(history, "createdDate") ?? Date(version, "when") ?? DateTimeOffset.MinValue;
                var container = c.TryGetProperty("container", out var ct2) && ct2.ValueKind == JsonValueKind.Object ? ct2 : default;
                items.Add(new ConfluenceContent(
                    id,
                    Str(c, "type") ?? "",
                    Str(c, "title") ?? "",
                    Link(c, "webui"),
                    c.TryGetProperty("body", out var b) && b.TryGetProperty("storage", out var st) ? Str(st, "value") : null,
                    User(history, "createdBy"),
                    created,
                    User(version, "by"),
                    Date(version, "when") ?? Date(hit, "lastModified") ?? created,
                    container.ValueKind == JsonValueKind.Object ? Str(container, "id") : null,
                    container.ValueKind == JsonValueKind.Object ? Str(container, "type") : null,
                    c.TryGetProperty("ancestors", out var a) && a.ValueKind == JsonValueKind.Array
                        ? [.. a.EnumerateArray().Where(x => Str(x, "type") == "comment").Select(x => Str(x, "id")!).Where(x => x is not null)]
                        : [],
                    c.TryGetProperty("space", out var sp) ? Str(sp, "key") : null));
            }
        }

        var size = root.TryGetProperty("size", out var sz) ? sz.GetInt32() : items.Count;
        var more = root.TryGetProperty("_links", out var links) && links.TryGetProperty("next", out _);
        return new(items, more && size > 0 ? (start + size).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>
    /// The CQL for a query. CQL reads dates in the person's Confluence time zone, so the window is written in that zone
    /// (or widened by a day when it is unknown); the connector filters exactly afterwards.
    /// </summary>
    public static string Cql(ConfluenceQuery query)
    {
        var zone = query.TimeZone is { Length: > 0 } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z) ? z : null;
        var from = zone is null ? query.From.AddDays(-1) : TimeZoneInfo.ConvertTime(query.From, zone);
        var types = string.Join(", ", query.Types);
        var cql = $"type in ({types}) AND lastmodified >= \"{from:yyyy/MM/dd HH:mm}\"";
        if (query.MentionsMe) cql += " AND mention = currentUser()";
        return cql + " ORDER BY lastmodified ASC";
    }

    private static string Api(ConfluenceSiteRef site) => $"https://api.atlassian.com/ex/confluence/{Uri.EscapeDataString(site.CloudId)}";

    private async Task<AtlassianToken> TokenAsync(Dictionary<string, string> body, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = JsonContent.Create(body, options: Json) }, ct);
        if (!response.IsSuccessStatusCode)
        {
            // invalid_grant: revoked, expired or an already-rotated refresh token. The body carries no secrets we log.
            throw new AtlassianAuthException($"Atlassian token endpoint answered {(int)response.StatusCode}.");
        }

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var r = doc.RootElement;
        return new AtlassianToken(Str(r, "access_token")!, Str(r, "refresh_token"), r.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600, Str(r, "scope") ?? "");
    }

    /// <summary>GET with the person's token. Null on 404 (gone) and 403 (no longer visible to them); 401 throws.</summary>
    private async Task<JsonDocument?> GetAsync(string url, string accessToken, CancellationToken ct)
    {
        using var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return request;
        }, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new AtlassianAuthException("Atlassian refused the access token (401).");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    /// <summary>Sends, waiting out 429s (and 503s) as Atlassian asks: Retry-After when given, else 1s, 2s, 4s.</summary>
    internal async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = make();
            var response = await http.SendAsync(request, ct);
            if (response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable))
            {
                return response;
            }

            var wait = RetryAfter(response) ?? TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
            response.Dispose();
            if (attempt >= MaxAttempts || wait > TimeSpan.FromSeconds(Math.Max(1, Options.MaxRetryWaitSeconds)))
            {
                throw new AtlassianRateLimitedException(wait);
            }

            await Delay(wait, ct);
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - clock.GetUtcNow() is var d && d > TimeSpan.Zero ? d : TimeSpan.Zero;
        return null;
    }

    private static ConfluenceTask ParseTask(JsonElement t) => new(
        Str(t, "id") ?? "",
        Str(t, "pageId"),
        Str(t, "blogPostId"),
        Str(t, "status") ?? "incomplete",
        t.TryGetProperty("body", out var b) && b.TryGetProperty("storage", out var s) ? Str(s, "value") : null,
        Str(t, "createdBy"),
        Str(t, "assignedTo"),
        Str(t, "completedBy"),
        Date(t, "createdAt") ?? DateTimeOffset.MinValue,
        Date(t, "updatedAt"),
        Date(t, "dueAt"),
        Date(t, "completedAt"));

    private static string? NextCursor(JsonElement root)
    {
        if (!root.TryGetProperty("_links", out var links) || Str(links, "next") is not { } next) return null;
        var q = next.IndexOf('?', StringComparison.Ordinal);
        if (q < 0) return null;
        foreach (var part in next[(q + 1)..].Split('&'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "cursor") return Uri.UnescapeDataString(kv[1]);
        }

        return null;
    }

    private static ConfluenceUser? User(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var u) || Str(u, "accountId") is not { } id) return null;
        return new ConfluenceUser(id, Str(u, "displayName") ?? Str(u, "publicName"), Str(u, "email"), Str(u, "accountType") == "app");
    }

    private static string? Link(JsonElement e, string name) =>
        e.TryGetProperty("_links", out var l) && Str(l, name) is { } v ? v : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
