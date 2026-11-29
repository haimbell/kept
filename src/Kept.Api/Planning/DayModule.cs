using System.Security.Claims;
using Kept.Api.Notifications;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Planning;

/// <summary>
/// GET /api/day?date=yyyy-MM-dd: the signed-in person's day as a calendar. Reading the day also brings the
/// week's plan up to date (stable: nothing moves unless something changed), and saves it. Reading today also
/// remembers it as what the person last saw, for the morning message.
/// </summary>
public sealed class DayModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/day", async (DateOnly? date, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, PlanViewBuilder views, PlanEntries entries, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var day = date ?? me.Today(clock);
            var outcome = await planning.PlanAsync(me.Id, day, ReplanMode.Week, ct);
            if (day == me.Today(clock))
            {
                await entries.TakeSnapshotAsync(me.Id, ct);
            }

            return Results.Ok(await views.DayAsync(outcome, day, ct));
        }).RequireAuthorization();
}
