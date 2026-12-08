using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Twenty;

/// <summary>
/// Twenty tells Kept when something it reads changes (issue #163), so a ticket someone takes and answers in three minutes
/// is still seen: each event brings the connection's sync forward to a few seconds from now, and the sync reads as it
/// always does. The 5-minute poll stays, for events that never arrive. Kept registers the webhook in Twenty when Twenty is
/// connected (<see cref="RegisterAsync"/>) and removes it on disconnect; when the API key may not manage webhooks, the
/// admin adds it by hand in Twenty with the address and secret Kept shows.
/// </summary>
public static class TwentyWebhooks
{
    public const string PathPrefix = "/api/hooks/twenty/";

    /// <summary>What Kept reads from Twenty; other objects' events are acknowledged and ignored.</summary>
    public static readonly string[] Objects = ["zendeskTicket", "task", "company", "person", "workspaceMember"];

    public static IReadOnlyList<string> Operations => [.. Objects.Select(o => o + ".*")];

    /// <summary>Events close together are one sync.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(3);

    /// <summary>Older than this, a signed request is a replay.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    public static string Path(Guid connectionId) => PathPrefix + connectionId;

    public static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// Twenty's signature: HMAC-SHA256 (hex) of "{timestamp}:{body}" with the webhook's secret, in X-Twenty-Webhook-Signature,
    /// the timestamp in X-Twenty-Webhook-Timestamp (milliseconds or seconds since the epoch, or an ISO date).
    /// </summary>
    public static bool Verify(string secret, string? timestamp, string? signature, byte[] body, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(signature) || When(timestamp) is not { } at || (now - at).Duration() > MaxAge)
        {
            return false;
        }

        byte[] signed = [.. Encoding.UTF8.GetBytes(timestamp + ":"), .. body];
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
        byte[] given;
        try { given = Convert.FromHexString(signature.Trim()); }
        catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    private static DateTimeOffset? When(string timestamp)
    {
        if (long.TryParse(timestamp, out var n))
        {
            return n > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(n) : DateTimeOffset.FromUnixTimeSeconds(n);
        }

        return DateTimeOffset.TryParse(timestamp, out var at) ? at : null;
    }

    /// <summary>The object an event is about: "zendeskTicket" from "zendeskTicket.updated" (eventName, or event).</summary>
    public static string? ObjectOf(JsonElement payload)
    {
        foreach (var name in new[] { "eventName", "event" })
        {
            if (payload.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String && e.GetString() is { } s && s.Contains('.'))
            {
                return s[..s.IndexOf('.')];
            }
        }

        return null;
    }

    /// <summary>
    /// Makes sure Twenty sends Kept its changes: a secret (kept across reconnects), and the webhook registered at
    /// <paramref name="publicBase"/> unless it already is. Never throws: a failure is kept in the settings for the admin,
    /// who can add the webhook by hand. Returns the settings to save.
    /// </summary>
    public static async Task<TwentySettings> RegisterAsync(ITwentyClient twenty, TwentySettings settings, Guid connectionId, string? publicBase, ILogger log, CancellationToken ct)
    {
        settings = settings with { WebhookSecret = settings.WebhookSecret ?? NewSecret() };
        if (settings.WebhookId is not null)
        {
            return settings;
        }

        if (publicBase is null || !Uri.TryCreate(publicBase, UriKind.Absolute, out var uri) || uri.IsLoopback || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return settings with { WebhookError = "Kept's address isn't reachable from Twenty (set Twenty__PublicUrl)." };
        }

        try
        {
            var id = await twenty.CreateWebhookAsync(settings, publicBase.TrimEnd('/') + Path(connectionId), Operations, settings.WebhookSecret!, ct);
            return settings with { WebhookId = id, WebhookError = null };
        }
        catch (Exception e) when (e is HttpRequestException or NotSupportedException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log.LogWarning(e, "Couldn't register the Twenty webhook; the poll still runs");
            return settings with { WebhookError = e is HttpRequestException { Message: { Length: > 0 } m } ? m : "Twenty refused to add the webhook." };
        }
    }
}

/// <summary>
/// POST /api/hooks/twenty/{connectionId}: an event from Twenty, signed with the connection's secret. A valid event about
/// something Kept reads brings that connection's sync forward (only ever earlier; a sync backing off after errors is left
/// alone). Always 200 for a valid request, so Twenty doesn't retry what Kept chose to ignore; 401 when the signature is wrong.
/// </summary>
public sealed class TwentyWebhookModule : IEndpointModule
{
    /// <summary>Twenty sends one record per event; anything bigger isn't ours.</summary>
    private const int MaxBody = 1 << 20;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost(TwentyWebhooks.PathPrefix + "{connectionId:guid}", async (Guid connectionId, HttpRequest request, KeptDbContext db, ISecretProtector protector,
            TimeProvider clock, CancellationToken ct) =>
        {
            if (request.ContentLength > MaxBody) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, ct);
            if (buffer.Length > MaxBody) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var body = buffer.ToArray();

            // No org yet: the connection says which, once the signature proves the caller knows its secret.
            var connection = await db.Connections.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                .SingleOrDefaultAsync(c => c.Id == connectionId && c.Provider == Providers.Twenty && c.Status != ConnectionStatus.Disconnected, ct);
            var secret = connection?.CredentialsCiphertext is { } cipher ? TwentySettings.FromJson(protector.Unprotect(cipher)).WebhookSecret : null;
            var now = clock.GetUtcNow();
            if (connection is null || secret is null
                || !TwentyWebhooks.Verify(secret, request.Headers["X-Twenty-Webhook-Timestamp"], request.Headers["X-Twenty-Webhook-Signature"], body, now))
            {
                return Results.Unauthorized();
            }

            string? about;
            try
            {
                using var doc = JsonDocument.Parse(body);
                about = TwentyWebhooks.ObjectOf(doc.RootElement);
            }
            catch (JsonException)
            {
                return Results.Ok();
            }

            await db.Connections.IgnoreQueryFilters([KeptDbContext.OrgFilter]).Where(c => c.Id == connectionId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastEventAt, now), ct);
            if (about is not null && TwentyWebhooks.Objects.Contains(about))
            {
                var key = JobLease.SyncKey(connectionId);
                var soon = now + TwentyWebhooks.Debounce;
                await db.JobLeases.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                    .Where(j => j.Key == key && j.NextRunAt > soon && j.Failures == 0)
                    .ExecuteUpdateAsync(s => s.SetProperty(j => j.NextRunAt, soon), ct);
            }

            return Results.Ok();
        }).AllowAnonymous();
}

/// <summary>On disconnect: the webhook Kept registered goes from Twenty too (best effort).</summary>
public sealed class TwentyWebhookRevoker(ITwentyClient twenty) : IConnectionRevoker
{
    public string Provider => Providers.Twenty;

    public async Task RevokeAsync(Connection connection, string credentials, CancellationToken ct)
    {
        var settings = TwentySettings.FromJson(credentials);
        if (settings.WebhookId is { } id)
        {
            await twenty.DeleteWebhookAsync(settings, id, ct);
        }
    }
}

/// <summary>Twenty__PublicUrl: where Twenty reaches Kept, when Kept is opened at another address (or behind a proxy).</summary>
public sealed class TwentyWebhookOptions
{
    public const string Section = "Twenty";

    public string? PublicUrl { get; set; }

    /// <summary>The configured address, else what Kept sees on the request.</summary>
    public string PublicBase(HttpContext http) =>
        PublicUrl is { Length: > 0 } configured ? configured.TrimEnd('/') : $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
}
