using System.Security.Claims;
using Kept.Api.Acceptance;
using Kept.Api.Platform;
using Kept.Api.Sources.Slack;
using Kept.Core.Notifications;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

public sealed record NotificationSettingsDto(bool ActNow, bool NeedsYou, bool Morning, bool CheckIns, NotificationChannel Channel);

/// <summary>The switches as saved; checkIns and channel may be left out (older clients) and keep what is saved.</summary>
public sealed record NotificationSettingsInput(bool ActNow, bool NeedsYou, bool Morning, bool? CheckIns = null, NotificationChannel? Channel = null);

/// <summary>
/// Whether Slack DMs can reach this person. bot: the admin added the Kept bot. connected: they connected their Slack.
/// interactive: Kept is on a public https address with the signing secret, so the buttons work; publicUrl: that address.
/// </summary>
public sealed record SlackDeliveryDto(bool Bot, bool Connected, bool Interactive, string? PublicUrl);

public sealed record PushDeviceDto(Guid Id, string Label, string Endpoint, DateTimeOffset CreatedAt, DateTimeOffset? LastSuccessAt, DateTimeOffset? LastFailureAt, int Failures);

/// <summary>
/// The person's own reminder level, read-only (their manager or an admin sets it). Only what it does: no id, no
/// default flag, no who-set-it, and nothing of what the manager tracks on Team.
/// </summary>
/// <param name="Key">"gentle", "firm" or "relentless" for a shipped level (its name is translated when <paramref name="Name"/> is null).</param>
public sealed record MyReminderLevelDto(string? Key, string? Name, int IntervalMinutes, bool AtBlockEnd, bool BySlack);

/// <summary>The settings page: the key a browser subscribes with, the person's choices, their devices and their reminder level.</summary>
public sealed record NotificationsDto(string PublicKey, NotificationSettingsDto Settings, IReadOnlyList<PushDeviceDto> Devices, SlackDeliveryDto Slack, MyReminderLevelDto Reminders);

public sealed record DeviceInput(string? Endpoint, string? P256dh, string? Auth, string? Label);

/// <summary>
/// My settings → Notifications: GET /api/notifications (with the person's own reminder level, read-only), PUT /api/notifications/settings (the per-type switches, check-ins
/// included, and where they go: push, Slack or both),
/// POST /api/notifications/devices (this browser's push subscription; subscribing again replaces it),
/// DELETE /api/notifications/devices/{id} and POST /api/notifications/test (a push to every device now).
/// </summary>
public sealed class NotificationsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/notifications").RequireAuthorization();

        group.MapGet("", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, NotificationService notifications, VapidKeyStore keys, SlackDm slack, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var dm = await slack.StatusAsync(me.Id, ct);
            var level = await ReminderLevels.ForAsync(db, me.Id, ct);
            return Results.Ok(new NotificationsDto((await keys.GetAsync(ct)).PublicKey, ToDto(await notifications.SettingsAsync(me.Id, ct)), await DevicesAsync(db, me.Id, ct),
                new SlackDeliveryDto(dm.BotReady, dm.Connected, dm.Interactive, dm.PublicUrl),
                new MyReminderLevelDto(level.Key, level.Name, level.IntervalMinutes, level.AtBlockEnd, level.BySlack)));
        });

        group.MapPut("/settings", async (NotificationSettingsInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, NotificationService notifications, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var settings = await notifications.SettingsAsync(me.Id, ct);
            if (db.Entry(settings).State == EntityState.Detached)
            {
                db.NotificationSettings.Add(settings);
            }

            settings.ActNow = input.ActNow;
            settings.NeedsYou = input.NeedsYou;
            settings.Morning = input.Morning;
            settings.CheckIns = input.CheckIns ?? settings.CheckIns;
            if (input.Channel is { } channel)
            {
                if (!Enum.IsDefined(channel))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["channel"] = ["Choose push, slack or both."] });
                }

                settings.Channel = channel;
            }

            settings.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(settings));
        });

        group.MapPost("/devices", async (DeviceInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var errors = Validate(input);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(p, users, db);
            var endpoint = input.Endpoint!.Trim();
            var label = string.IsNullOrWhiteSpace(input.Label) ? "Browser" : input.Label.Trim();
            label = label.Length > PushDevice.MaxLabelLength ? label[..PushDevice.MaxLabelLength] : label;
            var device = await db.PushDevices.SingleOrDefaultAsync(d => d.Endpoint == endpoint && d.UserId == me.Id, ct);
            if (device is null)
            {
                // The same browser signed in as someone else (or in another org) before: it now pushes to this person only.
                await db.PushDevices.IgnoreQueryFilters([KeptDbContext.OrgFilter]).Where(d => d.Endpoint == endpoint).ExecuteDeleteAsync(ct);
                device = new PushDevice { UserId = me.Id, Endpoint = endpoint, P256dh = input.P256dh!, Auth = input.Auth!, Label = label, CreatedAt = clock.GetUtcNow() };
                db.PushDevices.Add(device);
            }
            else
            {
                device.P256dh = input.P256dh!;
                device.Auth = input.Auth!;
                device.Label = label;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(device));
        });

        group.MapDelete("/devices/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var n = await db.PushDevices.Where(d => d.Id == id && d.UserId == me.Id).ExecuteDeleteAsync(ct);
            return n == 0 ? Results.NotFound() : Results.NoContent();
        });

        group.MapPost("/test", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, NotificationService notifications, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!await db.PushDevices.AnyAsync(d => d.UserId == me.Id, ct))
            {
                return Results.Conflict(new { code = "noDevice" });
            }

            return Results.Ok(await notifications.SendTestAsync(me.Id, ct));
        });
    }

    private static Dictionary<string, string[]> Validate(DeviceInput input)
    {
        var errors = new Dictionary<string, string[]>();
        // Push services are always https on a public name. The server posts to this URL, so an IP address or an
        // internal name (localhost, *.local, a bare host) is refused rather than reached.
        if (input.Endpoint is not { Length: > 0 and <= PushDevice.MaxEndpointLength } endpoint
            || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.')
            || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            errors["endpoint"] = ["Give the subscription's https endpoint."];
        }

        if (input.P256dh is not { Length: > 0 and <= 200 } || input.Auth is not { Length: > 0 and <= 100 })
        {
            errors["keys"] = ["Give the subscription's p256dh and auth keys."];
        }

        return errors;
    }

    private static NotificationSettingsDto ToDto(NotificationSettings s) => new(s.ActNow, s.NeedsYou, s.Morning, s.CheckIns, s.Channel);

    private static PushDeviceDto ToDto(PushDevice d) => new(d.Id, d.Label, d.Endpoint, d.CreatedAt, d.LastSuccessAt, d.LastFailureAt, d.Failures);

    private static async Task<List<PushDeviceDto>> DevicesAsync(KeptDbContext db, Guid userId, CancellationToken ct) =>
        (await db.PushDevices.AsNoTracking().Where(d => d.UserId == userId).OrderByDescending(d => d.CreatedAt).ToListAsync(ct)).Select(ToDto).ToList();
}
