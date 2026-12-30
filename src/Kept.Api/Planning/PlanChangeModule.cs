using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Planning;

/// <summary>OnlyPushed: leave the changed task where it is now and put back only the other work it pushed aside.</summary>
public sealed record UndoRequest(bool OnlyPushed = false);

/// <summary>
/// POST /api/plan/changes/{id}/undo: puts back a change to the plan from the last 24 hours, for whoever made it or whose plan
/// it is. 404 when it is neither theirs, too old or already undone; 409 (given) for a task someone else gave them.
/// </summary>
public sealed class PlanChangeModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/plan/changes/{id:guid}/undo", async (Guid id, UndoRequest? request, ClaimsPrincipal principal, UserManager<KeptUser> users,
            KeptDbContext db, PlanChangeService changes, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var (status, result) = await changes.UndoAsync(me, id, request?.OnlyPushed ?? false, ct);
            return status switch
            {
                UndoStatus.Ok => Results.Ok(result),
                UndoStatus.Given => Results.Conflict(new { code = "given" }),
                _ => Results.NotFound(),
            };
        }).RequireAuthorization();
}
