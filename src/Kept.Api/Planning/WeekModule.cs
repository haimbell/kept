using System.Security.Claims;
using Kept.Api.Notifications;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Planning;

/// <summary>
/// GET /api/week?start=yyyy-MM-dd: the planning week (Monday to Sunday) containing start, day by day. The week with
/// today in it is remembered as what the person last saw, for the morning message.
/// </summary>
public sealed class WeekModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/week", async (DateOnly? start, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, PlanViewBuilder views, PlanEntries entries, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var today = me.Today(clock);
            var outcome = await planning.PlanAsync(me.Id, start ?? today, ReplanMode.Week, ct);
            if (outcome.Inputs.Days.Any(d => d.Date == today))
            {
                await entries.TakeSnapshotAsync(me.Id, ct);
            }

            return Results.Ok(await views.WeekAsync(outcome, ct));
        }).RequireAuthorization();
}
