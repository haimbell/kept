using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Planning;

/// <param name="Date">Any day of the week to replan; today by default.</param>
/// <param name="Interrupt">Something arrived mid-day: place deadline-bound work in the rest of today only.</param>
public sealed record ReplanRequest(DateOnly? Date = null, bool Interrupt = false);

/// <summary>POST /api/plan/replan: "replan my day/week". Returns the day with the report of what moved and why.</summary>
public sealed class ReplanModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/plan/replan", async (ReplanRequest? request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, PlanViewBuilder views, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var day = request?.Date ?? me.Today(clock);
            var outcome = await planning.PlanAsync(me.Id, day, request?.Interrupt == true ? ReplanMode.Interrupt : ReplanMode.Week, ct);
            return Results.Ok(await views.DayAsync(outcome, day, ct));
        }).RequireAuthorization();
}
