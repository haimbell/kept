using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Google;

/// <summary>The real Google APIs over HTTPS. Read-only endpoints only.</summary>
public sealed class GoogleHttpClient(HttpClient http, IOptions<GoogleOptions> options) : IGoogleClient
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string UserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";
    private const string CalendarEvents = "https://www.googleapis.com/calendar/v3/calendars/primary/events";
    private const string GmailThreads = "https://gmail.googleapis.com/gmail/v1/users/me/threads";

    private static readonly string[] MetadataHeaders = ["From", "To", "Cc", "Subject", "Message-ID", "Precedence", "List-Unsubscribe", "Auto-Submitted"];

    private GoogleOptions Options => options.Value;

    public string AuthorizeUrl(string state, IReadOnlyCollection<string> scopes, string redirectUri, string? loginHint)
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = Options.ClientId ?? "",
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', scopes),
            // Offline for a refresh token; incremental so adding Gmail keeps the calendar grant.
            ["access_type"] = "offline",
            ["include_granted_scopes"] = "true",
            // The chooser too: a person may connect a work and a personal account.
            ["prompt"] = "select_account consent",
            ["state"] = state,
        };
        if (!string.IsNullOrWhiteSpace(loginHint))
        {
            query["login_hint"] = loginHint;
        }

        return AuthEndpoint + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public Task<GoogleToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = Options.ClientId ?? "",
            ["client_secret"] = Options.ClientSecret ?? "",
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
        }, ct);

    public Task<GoogleToken> RefreshAsync(string refreshToken, CancellationToken ct) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["client_id"] = Options.ClientId ?? "",
            ["client_secret"] = Options.ClientSecret ?? "",
            ["grant_type"] = "refresh_token",
        }, ct);

    public async Task<string> AccountEmailAsync(string accessToken, CancellationToken ct)
    {
        using var doc = await GetAsync(UserInfoEndpoint, accessToken, ct);
        return doc.RootElement.GetProperty("email").GetString() ?? throw new GoogleAuthException("Google returned no email.");
    }

    public async Task<GoogleEventsPage> ListEventsAsync(string accessToken, DateTimeOffset? from, DateTimeOffset? to, string? syncToken, string? pageToken, CancellationToken ct)
    {
        var q = new List<string> { "singleEvents=true", "maxResults=250", "showDeleted=" + (syncToken is null ? "false" : "true") };
        if (syncToken is not null)
        {
            q.Add("syncToken=" + Uri.EscapeDataString(syncToken));
        }
        else
        {
            if (from is { } f) q.Add("timeMin=" + Uri.EscapeDataString(f.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
            if (to is { } t) q.Add("timeMax=" + Uri.EscapeDataString(t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
        }

        if (pageToken is not null)
        {
            q.Add("pageToken=" + Uri.EscapeDataString(pageToken));
        }

        using var doc = await GetAsync($"{CalendarEvents}?{string.Join('&', q)}", accessToken, ct, gone: () => new GoogleSyncTokenExpiredException());
        var root = doc.RootElement;
        var items = new List<GoogleEvent>();
        if (root.TryGetProperty("items", out var list))
        {
            foreach (var e in list.EnumerateArray())
            {
                items.Add(new GoogleEvent(
                    e.GetProperty("id").GetString()!,
                    Str(e, "status") ?? "confirmed",
                    Str(e, "summary"),
                    When(e, "start"),
                    When(e, "end"),
                    Date(e, "start"),
                    Date(e, "end"),
                    Str(e, "eventType"),
                    Str(e, "transparency"),
                    e.TryGetProperty("attendees", out var a)
                        ? [.. a.EnumerateArray().Select(x => new GoogleAttendee(Str(x, "email") ?? "", Bool(x, "self"), Bool(x, "resource")))]
                        : [],
                    Str(e, "htmlLink")));
            }
        }

        return new GoogleEventsPage(items, Str(root, "nextPageToken"), Str(root, "nextSyncToken"));
    }

    public async Task<GoogleThreadsPage> SearchThreadsAsync(string accessToken, string query, string? pageToken, CancellationToken ct)
    {
        var url = $"{GmailThreads}?maxResults=100&q={Uri.EscapeDataString(query)}" + (pageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
        using var doc = await GetAsync(url, accessToken, ct);
        var ids = doc.RootElement.TryGetProperty("threads", out var threads)
            ? threads.EnumerateArray().Select(t => t.GetProperty("id").GetString()!).ToList()
            : [];
        return new GoogleThreadsPage(ids, Str(doc.RootElement, "nextPageToken"));
    }

    public async Task<GoogleThread> GetThreadAsync(string accessToken, string threadId, CancellationToken ct)
    {
        // format=metadata: headers and snippet only. Kept never asks Google for a message body.
        var url = $"{GmailThreads}/{Uri.EscapeDataString(threadId)}?format=metadata&" + string.Join('&', MetadataHeaders.Select(h => "metadataHeaders=" + h));
        using var doc = await GetAsync(url, accessToken, ct);
        var messages = new List<GoogleMessage>();
        if (doc.RootElement.TryGetProperty("messages", out var list))
        {
            foreach (var m in list.EnumerateArray())
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (m.TryGetProperty("payload", out var payload) && payload.TryGetProperty("headers", out var hs))
                {
                    foreach (var h in hs.EnumerateArray())
                    {
                        headers[h.GetProperty("name").GetString()!] = h.GetProperty("value").GetString() ?? "";
                    }
                }

                messages.Add(new GoogleMessage(
                    m.GetProperty("id").GetString()!,
                    long.Parse(Str(m, "internalDate") ?? "0", CultureInfo.InvariantCulture),
                    m.TryGetProperty("labelIds", out var labels) ? [.. labels.EnumerateArray().Select(l => l.GetString()!)] : [],
                    Str(m, "snippet"),
                    headers));
            }
        }

        return new GoogleThread(threadId, messages);
    }

    private async Task<GoogleToken> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var response = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            // invalid_grant: revoked, or expired (an External app in Testing ends grants after 7 days). The body carries no secrets.
            throw new GoogleAuthException($"Google token endpoint answered {(int)response.StatusCode}.", ErrorCode(body) == "invalid_grant");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new GoogleToken(
            root.GetProperty("access_token").GetString()!,
            Str(root, "refresh_token"),
            root.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600,
            Str(root, "scope") ?? "");
    }

    private async Task<JsonDocument> GetAsync(string url, string accessToken, CancellationToken ct, Func<Exception>? gone = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Gone && gone is not null)
        {
            throw gone();
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new GoogleAuthException($"Google refused the request ({(int)response.StatusCode}).");
        }

        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private static string? ErrorCode(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? Str(doc.RootElement, "error") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? When(JsonElement e, string name) =>
        e.TryGetProperty(name, out var w) && Str(w, "dateTime") is { } s ? DateTimeOffset.Parse(s, CultureInfo.InvariantCulture) : null;

    private static DateOnly? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var w) && Str(w, "date") is { } s ? DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
}
