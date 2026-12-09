using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// The real Slack Web API over HTTPS with the person's user token. Read-only methods only (plus auth.revoke on
/// disconnect). Paces itself by method tier and honours Slack's Retry-After: a short wait is slept through, a long
/// one stops the sync with <see cref="SlackRateLimitedException"/> so the next pass resumes from the cursor.
/// </summary>
public sealed class SlackHttpClient(HttpClient http, IOptions<SlackOptions> options, SlackRateGate gate, SlackPacing pacing) : ISlackClient
{
    public const string AuthorizeEndpoint = "https://slack.com/oauth/v2/authorize";
    private const string Api = "https://slack.com/api/";
    private const int MaxAttempts = 3;

    private SlackOptions Options => options.Value;
    private TimeSpan MaxWait => TimeSpan.FromSeconds(Math.Max(1, Options.MaxWaitSeconds));

    public string AuthorizeUrl(string state, IReadOnlyCollection<string> userScopes, string redirectUri, string? teamId)
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = Options.ClientId ?? "",
            // No bot scopes here: each person's connection reads only as them, with their own token. The bot (DMs only) is
            // installed once by the admin from Slack's app settings.
            ["scope"] = "",
            ["user_scope"] = string.Join(',', userScopes),
            ["redirect_uri"] = redirectUri,
            ["state"] = state,
        };
        if (!string.IsNullOrWhiteSpace(teamId))
        {
            query["team"] = teamId;
        }

        return AuthorizeEndpoint + "?" + string.Join('&', query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<SlackToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) =>
        Token(await PostAsync("oauth.v2.access", null, new Dictionary<string, string>
        {
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = Options.ClientId ?? "",
            ["client_secret"] = Options.ClientSecret ?? "",
        }, ct));

    public async Task<SlackToken> RefreshAsync(string refreshToken, CancellationToken ct) =>
        Token(await PostAsync("oauth.v2.access", null, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = Options.ClientId ?? "",
            ["client_secret"] = Options.ClientSecret ?? "",
        }, ct));

    public async Task<SlackIdentity> AuthTestAsync(string token, CancellationToken ct)
    {
        using var doc = await PostAsync("auth.test", token, [], ct);
        var r = doc.RootElement;
        return new SlackIdentity(Str(r, "user_id")!, Str(r, "team_id")!, Str(r, "team") ?? "", Str(r, "user") ?? "", Str(r, "url") ?? "https://slack.com/");
    }

    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        using var _ = await PostAsync("auth.revoke", token, [], ct);
    }

    public async Task<SlackPage<SlackConversation>> ConversationsAsync(SlackCall call, string? cursor, CancellationToken ct)
    {
        using var doc = await GetAsync(call, "users.conversations", new()
        {
            ["types"] = "public_channel,private_channel,mpim,im",
            ["exclude_archived"] = "true",
            ["limit"] = "200",
            ["cursor"] = cursor,
        }, ct);
        var items = Array(doc.RootElement, "channels").Select(c => new SlackConversation(
            Str(c, "id")!, Str(c, "name"), Bool(c, "is_im"), Bool(c, "is_mpim"), Bool(c, "is_private"), Str(c, "user"), Bool(c, "is_user_deleted"), Long(c, "created"))).ToList();
        return new(items, NextCursor(doc.RootElement));
    }

    public async Task<SlackPage<SlackMessage>> HistoryAsync(SlackCall call, string channel, string? oldest, string? cursor, CancellationToken ct)
    {
        using var doc = await GetAsync(call, "conversations.history", new() { ["channel"] = channel, ["oldest"] = oldest, ["limit"] = "100", ["cursor"] = cursor }, ct);
        return new([.. Array(doc.RootElement, "messages").Select(Message)], NextCursor(doc.RootElement));
    }

    public async Task<IReadOnlyList<SlackMessage>> BeforeAsync(SlackCall call, string channel, string latest, int limit, CancellationToken ct)
    {
        using var doc = await GetAsync(call, "conversations.history", new()
        {
            ["channel"] = channel,
            ["latest"] = latest,
            ["inclusive"] = "false",
            ["limit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, ct);
        return [.. Array(doc.RootElement, "messages").Select(Message)];
    }

    public async Task<string?> LastReadAsync(SlackCall call, string channel, CancellationToken ct)
    {
        using var doc = await GetAsync(call, "conversations.info", new() { ["channel"] = channel }, ct);
        return doc.RootElement.TryGetProperty("channel", out var c) && c.TryGetProperty("last_read", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
    }

    public async Task<SlackPage<SlackMessage>> RepliesAsync(SlackCall call, string channel, string threadTs, string? oldest, string? cursor, CancellationToken ct)
    {
        using var doc = await GetAsync(call, "conversations.replies", new() { ["channel"] = channel, ["ts"] = threadTs, ["oldest"] = oldest, ["limit"] = "100", ["cursor"] = cursor }, ct);
        return new([.. Array(doc.RootElement, "messages").Select(Message)], NextCursor(doc.RootElement));
    }

    public async Task<SlackSearchPage> SearchAsync(SlackCall call, string query, int page, CancellationToken ct)
    {
        using var doc = await GetAsync(call, "search.messages", new()
        {
            ["query"] = query,
            ["sort"] = "timestamp",
            ["sort_dir"] = "desc",
            ["count"] = "100",
            ["page"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, ct);
        var m = doc.RootElement.TryGetProperty("messages", out var found) ? found : default;
        var matches = m.ValueKind == JsonValueKind.Object ? Array(m, "matches").Select(x =>
        {
            var c = x.TryGetProperty("channel", out var ch) ? ch : default;
            return new SlackSearchMatch(
                c.ValueKind == JsonValueKind.Object ? Str(c, "id") ?? "" : "", c.ValueKind == JsonValueKind.Object ? Str(c, "name") : null,
                c.ValueKind == JsonValueKind.Object && Bool(c, "is_im"), c.ValueKind == JsonValueKind.Object && Bool(c, "is_mpim"),
                Str(x, "ts") ?? "", Str(x, "user"), Str(x, "username"), Str(x, "text"), Str(x, "permalink"), Str(x, "bot_id"));
        }).ToList() : [];
        var paging = m.ValueKind == JsonValueKind.Object && m.TryGetProperty("paging", out var p) ? p : default;
        var pages = paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty("pages", out var n) && n.TryGetInt32(out var pagesValue) ? pagesValue : 1;
        return new SlackSearchPage(matches, page, pages);
    }

    public async Task<SlackUser?> UserAsync(SlackCall call, string userId, CancellationToken ct)
    {
        try
        {
            using var doc = await GetAsync(call, "users.info", new() { ["user"] = userId }, ct);
            var u = doc.RootElement.GetProperty("user");
            var profile = u.TryGetProperty("profile", out var pr) ? pr : default;
            return new SlackUser(Str(u, "id")!, Str(u, "name") ?? userId, Str(u, "real_name"),
                profile.ValueKind == JsonValueKind.Object ? Str(profile, "display_name") : null, Bool(u, "is_bot") || userId == "USLACKBOT", Bool(u, "deleted"));
        }
        catch (SlackApiException e) when (e.Error is "user_not_found" or "user_not_visible")
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<SlackUserGroup>> UserGroupsAsync(SlackCall call, string userId, CancellationToken ct)
    {
        try
        {
            using var doc = await GetAsync(call, "usergroups.list", new() { ["include_users"] = "true" }, ct);
            return [.. Array(doc.RootElement, "usergroups")
                .Where(g => Array(g, "users").Any(u => u.GetString() == userId))
                .Select(g => new SlackUserGroup(Str(g, "id")!, Str(g, "handle") ?? ""))];
        }
        catch (SlackApiException e) when (e.Error is "paid_teams_only" or "missing_scope" or "not_allowed_token_type")
        {
            // Free workspaces have no user groups; a person who unticked the scope just gets no group mentions.
            return [];
        }
    }

    public async Task<IReadOnlyList<SlackReminder>> RemindersAsync(SlackCall call, CancellationToken ct)
    {
        try
        {
            using var doc = await GetAsync(call, "reminders.list", [], ct);
            return [.. Array(doc.RootElement, "reminders").Select(r => new SlackReminder(
                Str(r, "id")!, Str(r, "user"), Str(r, "text") ?? "", Long(r, "time"), Long(r, "complete_ts"), Bool(r, "recurring")))];
        }
        catch (SlackApiException e) when (e.Error is "missing_scope")
        {
            return [];
        }
    }

    // ---------- HTTP ----------

    private Task<JsonDocument> GetAsync(SlackCall call, string method, Dictionary<string, string?> query, CancellationToken ct)
    {
        var qs = string.Join('&', query.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value!)}"));
        return SendAsync(call.TeamId, method, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, Api + method + (qs.Length > 0 ? "?" + qs : ""));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", call.Token);
            return request;
        }, ct);
    }

    private Task<JsonDocument> PostAsync(string method, string? token, Dictionary<string, string> form, CancellationToken ct) =>
        SendAsync("oauth", method, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, Api + method) { Content = new FormUrlEncodedContent(form) };
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return request;
        }, ct);

    private async Task<JsonDocument> SendAsync(string teamId, string method, Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (!gate.TryReserve(teamId, method, MaxWait, out var wait))
            {
                throw new SlackRateLimitedException(method, wait);
            }

            await pacing.DelayAsync(wait, ct);
            using var request = build();
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
                gate.Block(teamId, method, retryAfter);
                if (retryAfter > MaxWait || attempt >= MaxAttempts)
                {
                    throw new SlackRateLimitedException(method, retryAfter);
                }

                continue;
            }

            if ((int)response.StatusCode >= 500 && attempt < MaxAttempts)
            {
                await pacing.DelayAsync(TimeSpan.FromSeconds(attempt * 2), ct);
                continue;
            }

            response.EnsureSuccessStatusCode();
            var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                return doc;
            }

            var error = Str(doc.RootElement, "error") ?? "unknown_error";
            doc.Dispose();
            if (error == "ratelimited")
            {
                throw new SlackRateLimitedException(method, TimeSpan.FromSeconds(30));
            }

            throw error is "invalid_auth" or "not_authed" or "token_revoked" or "token_expired" or "account_inactive" or "invalid_refresh_token" or "invalid_code" or "code_already_used"
                ? new SlackAuthException(error)
                : new SlackApiException(method, error);
        }
    }

    private static SlackToken Token(JsonDocument doc)
    {
        using (doc)
        {
            var r = doc.RootElement;
            var user = r.TryGetProperty("authed_user", out var u) && u.ValueKind == JsonValueKind.Object ? u : r;
            var team = r.TryGetProperty("team", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            var token = Str(user, "access_token") ?? throw new SlackAuthException("no_user_token");
            return new SlackToken(
                token,
                Str(user, "id") ?? "",
                team.ValueKind == JsonValueKind.Object ? Str(team, "id") ?? "" : "",
                team.ValueKind == JsonValueKind.Object ? Str(team, "name") : null,
                Str(user, "scope") ?? "",
                Str(user, "refresh_token"),
                user.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var seconds) ? seconds : null);
        }
    }

    private static SlackMessage Message(JsonElement m) => new(
        Str(m, "ts") ?? "", Str(m, "user"), Str(m, "text"), Str(m, "thread_ts"), Str(m, "bot_id"), Str(m, "subtype"),
        m.TryGetProperty("reply_users", out var ru) && ru.ValueKind == JsonValueKind.Array ? [.. ru.EnumerateArray().Select(x => x.GetString() ?? "")] : null,
        Str(m, "latest_reply"));

    private static string? NextCursor(JsonElement root) =>
        root.TryGetProperty("response_metadata", out var meta) && meta.ValueKind == JsonValueKind.Object && Str(meta, "next_cursor") is { Length: > 0 } c ? c : null;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static long Long(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt64(out var l) ? l : 0;
}
