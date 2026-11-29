using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// The Kept bot, the one thing in Kept that writes to Slack, and only this: it opens a DM with a person and posts or
/// updates Kept's own messages there (check-ins and the alerts they chose to get in Slack). Bot scopes chat:write and
/// im:write; it never posts in channels and never as a person. Tests replace it; nothing else talks to Slack as the bot.
/// </summary>
public interface ISlackBot
{
    /// <summary>auth.test with the bot token: the workspace it belongs to. Throws <see cref="SlackAuthException"/> when Slack refuses it.</summary>
    Task<string> TeamOfAsync(string botToken, CancellationToken ct);

    /// <summary>conversations.open with one person: the DM channel id.</summary>
    Task<string> OpenDmAsync(string botToken, string slackUserId, CancellationToken ct);

    /// <summary>chat.postMessage: the message's ts.</summary>
    Task<string> PostAsync(string botToken, string channel, string text, JsonArray blocks, CancellationToken ct);

    /// <summary>chat.update of a message the bot posted.</summary>
    Task UpdateAsync(string botToken, string channel, string ts, string text, JsonArray blocks, CancellationToken ct);
}

public sealed class SlackBotClient(HttpClient http) : ISlackBot
{
    private const string Api = "https://slack.com/api/";

    public async Task<string> TeamOfAsync(string botToken, CancellationToken ct)
    {
        using var doc = await CallAsync("auth.test", botToken, new JsonObject(), ct);
        return Str(doc.RootElement, "team_id") ?? "";
    }

    public async Task<string> OpenDmAsync(string botToken, string slackUserId, CancellationToken ct)
    {
        using var doc = await CallAsync("conversations.open", botToken, new JsonObject { ["users"] = slackUserId }, ct);
        return doc.RootElement.TryGetProperty("channel", out var c) && Str(c, "id") is { } id ? id : throw new SlackApiException("conversations.open", "no_channel");
    }

    public async Task<string> PostAsync(string botToken, string channel, string text, JsonArray blocks, CancellationToken ct)
    {
        using var doc = await CallAsync("chat.postMessage", botToken, new JsonObject
        {
            ["channel"] = channel,
            ["text"] = text,
            ["blocks"] = blocks.DeepClone(),
            ["unfurl_links"] = false,
            ["unfurl_media"] = false,
        }, ct);
        return Str(doc.RootElement, "ts") ?? throw new SlackApiException("chat.postMessage", "no_ts");
    }

    public async Task UpdateAsync(string botToken, string channel, string ts, string text, JsonArray blocks, CancellationToken ct)
    {
        using var _ = await CallAsync("chat.update", botToken, new JsonObject { ["channel"] = channel, ["ts"] = ts, ["text"] = text, ["blocks"] = blocks.DeepClone() }, ct);
    }

    private async Task<JsonDocument> CallAsync(string method, string token, JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + method)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new SlackRateLimitedException(method, response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30));
        }

        response.EnsureSuccessStatusCode();
        var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            return doc;
        }

        var error = Str(doc.RootElement, "error") ?? "unknown_error";
        doc.Dispose();
        throw error is "invalid_auth" or "not_authed" or "token_revoked" or "account_inactive" or "not_allowed_token_type"
            ? new SlackAuthException(error)
            : new SlackApiException(method, error);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>The bot scopes Kept's Slack app asks for, only to DM people what they chose to get in Slack.</summary>
public static class SlackBotScopes
{
    /// <summary>Post and update Kept's own messages in the DM.</summary>
    public const string ChatWrite = "chat:write";

    /// <summary>Open the DM with the person.</summary>
    public const string ImWrite = "im:write";

    public static readonly IReadOnlyList<string> All = [ChatWrite, ImWrite];
}

/// <summary>Whether an address is one Slack (and a phone off the office network) can reach: https on a public DNS name.</summary>
public static class PublicAddress
{
    public static bool LooksPublic(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.')
        && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) && !uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
        && !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
}
