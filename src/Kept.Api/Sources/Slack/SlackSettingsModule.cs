using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Slack;

public sealed record SlackSettingsDto(IReadOnlyList<string> IgnoredChannels, bool CountBots, bool Reminders, int UnreadWaitMinutes, int ReadWaitMinutes);

/// <summary>Slack for the Connections screen: configured, what Kept reads (for the consent screen), and the admin's settings (admins only).</summary>
public sealed record SlackInfoDto(bool Configured, bool EventsConfigured, IReadOnlyList<string> Scopes, string RedirectUri, SlackSettingsDto? Settings);

public sealed record SlackSettingsInput(List<string>? IgnoredChannels, bool? CountBots, bool? Reminders, int? UnreadWaitMinutes = null, int? ReadWaitMinutes = null);

/// <summary><c>GET /api/connections/slack</c> and the admin's <c>PUT /api/connections/slack/settings</c>: ignored channels, bots, reminders, how long DMs wait.</summary>
public sealed class SlackSettingsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/connections/slack").RequireAuthorization();

        group.MapGet("/", async (HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IOptions<SlackOptions> options, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var settings = me.IsAdmin ? Dto(await db.SlackSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SlackSettings()) : null;
            return Results.Ok(new SlackInfoDto(options.Value.Enabled, !string.IsNullOrWhiteSpace(options.Value.SigningSecret), SlackScopes.All,
                SlackOAuthModule.RedirectUri(http, options.Value), settings));
        });

        group.MapPut("/settings", async (SlackSettingsInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var channels = (input.IgnoredChannels ?? []).Select(SlackSettings.NormalizeChannel).OfType<string>().Distinct().ToList();
            if (channels.Count > SlackSettings.MaxIgnoredChannels)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["ignoredChannels"] = [$"At most {SlackSettings.MaxIgnoredChannels} channels."] });
            }

            if (input.UnreadWaitMinutes is < 0 or > SlackSettings.MaxWaitMinutes || input.ReadWaitMinutes is < 0 or > SlackSettings.MaxWaitMinutes)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["wait"] = [$"Waits are 0 to {SlackSettings.MaxWaitMinutes} minutes."] });
            }

            var row = await db.SlackSettings.FirstOrDefaultAsync(ct);
            if (row is null)
            {
                row = new SlackSettings { OrgId = me.OrgId };
                db.SlackSettings.Add(row);
            }

            row.IgnoredChannels = channels;
            row.CountBots = input.CountBots ?? row.CountBots;
            row.Reminders = input.Reminders ?? row.Reminders;
            row.UnreadWaitMinutes = input.UnreadWaitMinutes ?? row.UnreadWaitMinutes;
            row.ReadWaitMinutes = input.ReadWaitMinutes ?? row.ReadWaitMinutes;
            row.UpdatedAt = clock.GetUtcNow();
            row.UpdatedById = me.Id;
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(row));
        });
    }

    private static SlackSettingsDto Dto(SlackSettings s) => new([.. s.IgnoredChannels.Select(c => SlackSettings.IsChannelId(c) ? c : "#" + c)], s.CountBots, s.Reminders, s.UnreadWaitMinutes, s.ReadWaitMinutes);
}
