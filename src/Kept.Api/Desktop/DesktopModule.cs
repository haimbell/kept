using System.Reflection;
using System.Security.Claims;
using Kept.Api.Notifications;
using Kept.Api.Platform;
using Kept.Core.Notifications;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Desktop;

/// <summary>What the desktop app checks an address against before it opens it: this is a Kept server, and which.</summary>
public sealed record DesktopHelloDto(string App, string Version, int Desktop);

/// <summary>Where the web app sends people for the desktop app; null hides the offer for that system.</summary>
public sealed record DesktopDownloadsDto(string? Mac, string? Windows);

/// <param name="Replaces">The app's previous token, when it had one: that device goes (also when it was someone else's, e.g. after signing in as another person).</param>
public sealed record DesktopDeviceInput(string? Label, string? Replaces);

/// <summary>The new device: its id, whose it is, the endpoint the settings page shows it by, and the token the app polls with (shown once).</summary>
public sealed record DesktopDeviceDto(Guid Id, Guid UserId, string Endpoint, string Token);

/// <summary>One notification as the app shows it: the same words, link and tag as the push a browser would get.</summary>
public sealed record DesktopNotificationDto(Guid Id, string Title, string Body, string Url, string Tag, string? Type, bool Urgent);

/// <param name="Cursor">Pass back as <c>after</c> next time.</param>
public sealed record DesktopInboxDto(DateTimeOffset Cursor, IReadOnlyList<DesktopNotificationDto> Items);

/// <summary>
/// The desktop app (see <see cref="DesktopDevices"/>):
/// <list type="bullet">
/// <item><c>GET /api/desktop/hello</c>, anonymous: identifies a Kept server.</item>
/// <item><c>GET /api/desktop/downloads</c>, anonymous: the installers the web app offers on Mac and Windows
/// (<c>Desktop:MacDownload</c>, <c>Desktop:WindowsDownload</c>; default this repo's latest release, empty hides it).</item>
/// <item><c>POST /api/desktop/devices</c>, signed in (the app's window posts it once): adds the app as one of the person's
/// devices and returns its token; <c>replaces</c> (the previous token) removes the app's previous device.</item>
/// <item><c>GET /api/desktop/inbox?after=</c> with <c>X-Kept-Device: {token}</c>: what went out to the person since
/// <c>after</c> (at most <see cref="Hold"/> back), composed per push the way the notify job composed it, including
/// what reached none of their devices because the app wasn't running. Each call records that the app is collecting. 401 once the
/// device was removed (My settings → Notifications, or signing in as someone else), so the app pairs again.</item>
/// </list>
/// Removing the device is the settings page's own DELETE /api/notifications/devices/{id}.
/// </summary>
public sealed class DesktopModule : IEndpointModule
{
    public const string TokenHeader = "X-Kept-Device";

    /// <summary>How long a sent notification waits for the app, like a push service's time to live.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromHours(12);

    /// <summary>The release assets the Desktop workflow publishes on a <c>desktop-v*</c> tag, under fixed names.</summary>
    public const string MacDownload = "https://github.com/haimbell/kept/releases/latest/download/Kept-mac.dmg";
    public const string WindowsDownload = "https://github.com/haimbell/kept/releases/latest/download/Kept-windows-setup.exe";

    private static readonly string Version = typeof(DesktopModule).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/desktop/hello", () => Results.Ok(new DesktopHelloDto("kept", Version, 1))).AllowAnonymous();

        app.MapGet("/api/desktop/downloads", (IConfiguration config) =>
        {
            static string? Link(string? value, string fallback) => value is null ? fallback : string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            return Results.Ok(new DesktopDownloadsDto(Link(config["Desktop:MacDownload"], MacDownload), Link(config["Desktop:WindowsDownload"], WindowsDownload)));
        }).AllowAnonymous();

        app.MapPost("/api/desktop/devices", async (DesktopDeviceInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (input.Replaces is { Length: > 20 and < 200 } old)
            {
                // Holding the token is the proof it is this app's device, whoever it belonged to.
                var oldHash = DesktopDevices.Hash(old);
                await db.PushDevices.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                    .Where(d => d.Auth == oldHash && d.P256dh.StartsWith(DesktopDevices.Marker)).ExecuteDeleteAsync(ct);
            }

            var label = string.IsNullOrWhiteSpace(input.Label) ? "Kept desktop" : input.Label.Trim();
            var token = DesktopDevices.NewToken();
            var device = new PushDevice
            {
                UserId = me.Id,
                Endpoint = DesktopDevices.NewEndpoint(),
                // Just paired from the running app: it is collecting.
                P256dh = DesktopDevices.Seen(clock.GetUtcNow()),
                Auth = DesktopDevices.Hash(token),
                Label = label.Length > PushDevice.MaxLabelLength ? label[..PushDevice.MaxLabelLength] : label,
                CreatedAt = clock.GetUtcNow(),
            };
            db.PushDevices.Add(device);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new DesktopDeviceDto(device.Id, me.Id, device.Endpoint, token));
        }).RequireAuthorization();

        app.MapGet("/api/desktop/inbox", async (HttpRequest request, DateTimeOffset? after, KeptDbContext db, ICurrentOrg currentOrg, NotificationService notifications,
            TimeProvider clock, CancellationToken ct) =>
        {
            if (request.Headers[TokenHeader].ToString() is not { Length: > 20 and < 200 } token)
            {
                return Results.Unauthorized();
            }

            var hash = DesktopDevices.Hash(token);
            var device = await db.PushDevices.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                .SingleOrDefaultAsync(d => d.Auth == hash && d.P256dh.StartsWith(DesktopDevices.Marker), ct);
            if (device is null || !DesktopDevices.Is(device))
            {
                return Results.Unauthorized();
            }

            using var _ = currentOrg.Use(device.OrgId);
            var now = clock.GetUtcNow();
            DesktopDevices.Collected(device, now);
            await db.SaveChangesAsync(ct);
            // First call: start from now, not from history. Never further back than the hold or the device itself.
            var from = after ?? now;
            from = Max(from, Max(now - Hold, device.CreatedAt));
            var route = await notifications.RouteAsync(device.UserId, await notifications.SettingsAsync(device.UserId, ct), ct);
            var rows = route.Push
                ? await db.Notifications.AsNoTracking()
                    .Where(n => n.UserId == device.UserId && (n.Outcome == NotificationOutcome.Sent || n.Outcome == NotificationOutcome.NotDelivered) && n.SentAt > from)
                    .OrderBy(n => n.SentAt).ThenBy(n => n.Id).Take(200).ToListAsync(ct)
                : [];
            if (rows.Count == 0)
            {
                return Results.Ok(new DesktopInboxDto(after is null ? now : from, []));
            }

            var person = await notifications.PersonAsync(device.UserId, ct);
            return Results.Ok(new DesktopInboxDto(rows.Max(n => n.SentAt!.Value), Compose(rows, new NotificationText(person.Language, person.Zone))));
        }).AllowAnonymous();
    }

    /// <summary>
    /// The pushes as the notify job sent them: everything sent in one pass went out together, the morning message on
    /// its own and each check-in on its own (here without answer buttons: a click opens the question in Kept).
    /// </summary>
    public static List<DesktopNotificationDto> Compose(IReadOnlyList<Notification> sent, NotificationText text)
    {
        var result = new List<DesktopNotificationDto>();
        foreach (var pass in sent.GroupBy(n => n.SentAt))
        {
            foreach (var n in pass.Where(n => n.Type == NotificationType.CheckIn))
            {
                result.Add(new DesktopNotificationDto(n.Id, n.Title, n.Body, n.Url, "kept-checkin", nameof(NotificationType.CheckIn), Urgent: true));
            }

            foreach (var batch in pass.Where(n => n.Type != NotificationType.CheckIn).GroupBy(n => n.Type == NotificationType.Morning))
            {
                var items = batch.ToList();
                var push = text.Compose(items);
                result.Add(new DesktopNotificationDto(items.Min(n => n.Id), push.Title, push.Body, push.Url, push.Tag, push.Type?.ToString(),
                    items.Any(n => n.Type == NotificationType.ActNow)));
            }
        }

        return result;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
