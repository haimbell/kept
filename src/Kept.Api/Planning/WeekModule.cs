using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Planning;

/// <summary>GET /api/week?start=yyyy-MM-dd: the planning week (Monday to Sunday) containing start, day by day.</summary>
public sealed class WeekModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/week", async (DateOnly? start, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, PlanViewBuilder views, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var outcome = await planning.PlanAsync(me.Id, start ?? me.Today(clock), ReplanMode.Week, ct);
            return Results.Ok(await views.WeekAsync(outcome, ct));
        }).RequireAuthorization();
}
