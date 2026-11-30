using System.Net;
using System.Text.Json;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using KeptDevice = Kept.Core.Notifications.PushDevice;

namespace Kept.Api.Notifications;

public enum PushResult
{
    Delivered = 0,

    /// <summary>404 or 410: the subscription no longer exists; delete the device.</summary>
    Gone = 1,

    Failed = 2,
}

/// <summary>Sends one encrypted Web Push message to one device. Tests replace it; nothing else talks to push services.</summary>
public interface IPushSender
{
    Task<PushResult> SendAsync(KeptDevice device, PushPayload payload, bool urgent, CancellationToken ct);
}

/// <summary>
/// Web Push over HTTP with VAPID (RFC 8030, 8291, 8292) through Lib.Net.Http.WebPush (MIT): the payload is encrypted
/// to the browser's keys (aes128gcm) and signed with the install's VAPID key. No third party besides the browser's own
/// push service sees it, and that service sees only ciphertext.
/// </summary>
public sealed class WebPushSender(HttpClient http, VapidKeyStore keys, IServiceScopeFactory scopes, IOptions<PushOptions> options, TimeProvider clock, ILogger<WebPushSender> log) : IPushSender
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string? _subject;

    public async Task<PushResult> SendAsync(KeptDevice device, PushPayload payload, bool urgent, CancellationToken ct)
    {
        // The desktop app has no push service to call: it collects what was sent from /api/desktop/inbox.
        if (Desktop.DesktopDevices.Is(device))
        {
            return Desktop.DesktopDevices.Send(device, clock.GetUtcNow());
        }

        var pair = await keys.GetAsync(ct);
        using var vapid = new VapidAuthentication(pair.PublicKey, pair.PrivateKey) { Subject = await SubjectAsync(ct) };
        var client = new PushServiceClient(http) { AutoRetryAfter = false };
        var subscription = new PushSubscription { Endpoint = device.Endpoint };
        subscription.SetKey(PushEncryptionKeyName.P256DH, device.P256dh);
        subscription.SetKey(PushEncryptionKeyName.Auth, device.Auth);
        var message = new PushMessage(Serialize(payload))
        {
            // Act now is worth waking a phone for and stale after an hour; the rest can wait for the device.
            Urgency = urgent ? PushMessageUrgency.High : PushMessageUrgency.Normal,
            TimeToLive = urgent ? 3600 : 12 * 3600,
        };
        try
        {
            await client.RequestPushMessageDeliveryAsync(subscription, message, vapid, VapidAuthenticationScheme.Vapid, ct);
            return PushResult.Delivered;
        }
        catch (PushServiceClientException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushResult.Gone;
        }
        catch (Exception e) when (e is PushServiceClientException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Push to {Host} failed", Host(device.Endpoint));
            return PushResult.Failed;
        }
    }

    /// <summary>
    /// What the service worker reads (public/sw.js): title, body, url, tag, type ("ActNow", "CheckIn"…), and for a
    /// check-in or a task to accept its token, buttons ([{ action, title, open? }]) and where to post the answer.
    /// </summary>
    public static string Serialize(PushPayload payload) => JsonSerializer.Serialize(new
    {
        payload.Title,
        payload.Body,
        payload.Url,
        payload.Tag,
        Type = payload.Type?.ToString(),
        payload.Token,
        payload.AnswerPath,
        Actions = payload.Actions?.Select(a => a.Open is null ? (object)new { a.Action, a.Title } : new { a.Action, a.Title, a.Open }),
    }, Json);

    /// <summary>Push__Subject, else the first admin's email (push services want a contact for the sender).</summary>
    private async Task<string> SubjectAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(options.Value.Subject))
        {
            return options.Value.Subject.Trim();
        }

        if (_subject is { } cached)
        {
            return cached;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var adminRole = await db.Roles.Where(r => r.Name == Roles.Admin).Select(r => r.Id).SingleOrDefaultAsync(ct);
        var email = await db.Users.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == adminRole) && u.Email != null)
            .OrderBy(u => u.CreatedAt).Select(u => u.Email).FirstOrDefaultAsync(ct);
        return _subject = email is null ? "mailto:kept@localhost" : $"mailto:{email}";
    }

    private static string Host(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.Host : "?";
}
