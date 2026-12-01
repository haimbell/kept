using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Sources;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// One app the person connected: a source Kept reads for them (kind "source") or a chatbot that reaches Kept for them
/// (kind "chatbot"). Health of a source: ok, waiting (no sync yet), failing (the last sync failed) or reconnect (its
/// sign-in ended). Never the account, the error text or anything read through it.
/// </summary>
/// <param name="LastSyncAt">A source's last successful sync; a chatbot's last call.</param>
public sealed record PersonAppDto(string Kind, string Provider, Localized Name, string Icon, DateTimeOffset ConnectedAt, DateTimeOffset? LastSyncAt, string? Health, bool Sample);

/// <param name="LastActiveAt">Their last sign-in or signed-in call, to within a few minutes; null when never seen.</param>
public sealed record PersonTodayDto(Guid Id, string Name, string TimeZone, DateTimeOffset? LastActiveAt, IReadOnlyList<PersonAppDto> Apps, ManagerDayDto Day);

/// <summary>
/// GET /api/people/{id}/today: an admin's look at one person today (Person screen): their day as the week shows it
/// (same privacy), the apps they connected with how each is syncing, and when they were last active. Admins only.
/// </summary>
public sealed class PersonTodayModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/people/{id:guid}/today", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TeamLoadService loads, IEnumerable<ProviderInfo> catalog, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && u.OrgId == me.OrgId, ct);
            if (user is null) return Results.NotFound();
            if (!me.IsAdmin) return Results.Forbid();

            var zone = TeamLoadService.Zone(user.TimeZone);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
            var outcome = await planning.PlanAsync(id, today, ReplanMode.Week, ct);
            var load = (await loads.LoadAsync([id], outcome.Inputs.WeekStart, outcome.Inputs.WeekStart.DayOfWeek, TeamLoadService.StandingWeeks, ct)).Single();
            var day = PersonWeekModule.Day(outcome, outcome.Inputs.Days.Single(d => d.Date == today), me.Id, load.Current.Days.Single(x => x.Date == today));

            return Results.Ok(new PersonTodayDto(user.Id, user.DisplayName, user.TimeZone, user.LastActiveAt, await AppsAsync(db, id, catalog, clock.GetUtcNow(), ct), day));
        }).RequireAuthorization();

    private static async Task<List<PersonAppDto>> AppsAsync(KeptDbContext db, Guid userId, IEnumerable<ProviderInfo> catalog, DateTimeOffset now, CancellationToken ct)
    {
        // The last registration for a provider wins, as on Connections.
        var info = catalog.GroupBy(p => p.Provider).ToDictionary(g => g.Key, g => g.Last());
        var connections = await db.Connections.AsNoTracking()
            .Where(c => c.Scope == ConnectionScope.User && c.UserId == userId && c.Status != ConnectionStatus.Disconnected)
            .OrderBy(c => c.ConnectedAt).ToListAsync(ct);
        var ids = connections.Select(c => c.Id).ToList();
        var failing = await db.JobLeases.AsNoTracking().Where(j => j.ConnectionId != null && ids.Contains(j.ConnectionId.Value) && j.LastError != null)
            .Select(j => j.ConnectionId!.Value).ToListAsync(ct);

        var sources = connections.Select(c => new PersonAppDto("source", c.Provider,
            info.TryGetValue(c.Provider, out var p) ? p.Name : new Localized(IntakeRules.ProviderName(c.Provider), IntakeRules.ProviderName(c.Provider)),
            p?.Icon ?? "link", c.ConnectedAt, c.LastSyncedAt,
            c.Status == ConnectionStatus.NeedsAttention ? "reconnect" : failing.Contains(c.Id) ? "failing" : c.LastSyncedAt is null ? "waiting" : "ok",
            c.IsSample));

        // Chatbots: the OAuth clients they approved and their personal access tokens, by the name given to them.
        var clients = await db.McpClients.AsNoTracking().Where(c => c.UserId == userId && c.RevokedAt == null)
            .Select(c => new { c.Name, c.CreatedAt, c.LastUsedAt }).ToListAsync(ct);
        var tokens = await db.PersonalAccessTokens.AsNoTracking().Where(t => t.UserId == userId && t.RevokedAt == null && (t.ExpiresAt == null || t.ExpiresAt > now))
            .Select(t => new { t.Name, t.CreatedAt, t.LastUsedAt }).ToListAsync(ct);
        var chatbots = clients.Concat(tokens).OrderBy(c => c.CreatedAt)
            .Select(c => new PersonAppDto("chatbot", "mcp", new Localized(c.Name, c.Name), "chat", c.CreatedAt, c.LastUsedAt, null, false));

        return [.. sources, .. chatbots];
    }
}
