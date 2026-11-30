using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

public sealed record PriorityRequest(Horizon Horizon, int Rank);

public sealed record PriorityDto(Guid TaskId, Horizon Horizon, int Rank);

/// <summary>
/// GET and PUT /api/people/{id}/tasks/{taskId}/priority: a manager changes when work they gave someone matters (horizon)
/// and how it ranks within that (0–100), from the Person screen. Only work the viewer gave them, open and not private;
/// the rest of their week stays busy and is theirs to order. The rank is pinned so Kept's own ranking keeps it, the
/// person's week is replanned, and a <see cref="PlanEventKind.Reprioritised"/> event tells them (Needs you push).
/// </summary>
public sealed class PersonPriorityModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/people/{id:guid}/tasks/{taskId:guid}/priority").RequireAuthorization();

        group.MapGet("/", async (Guid id, Guid taskId, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await GivenAsync(me, db, id, taskId, ct);
            return item is null ? Results.NotFound() : Results.Ok(new PriorityDto(item.Id, item.Horizon, item.Rank));
        });

        group.MapPut("/", async (Guid id, Guid taskId, PriorityRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            if (!Enum.IsDefined(request.Horizon))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["horizon"] = ["Pick today, this week or when there's room."] });
            }

            if (request.Rank is < WorkItem.MinRank or > WorkItem.MaxRank)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["rank"] = ["Rank runs from 0 (lowest) to 100 (highest)."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await GivenAsync(me, db, id, taskId, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            var changed = new List<string>();
            if (item.Horizon != request.Horizon)
            {
                item.Horizon = request.Horizon;
                changed.Add("horizon");
            }

            if (item.Rank != request.Rank)
            {
                item.Rank = request.Rank;
                changed.Add("rank");
            }

            if (changed.Count == 0)
            {
                return Results.Ok(new PriorityDto(item.Id, item.Horizon, item.Rank));
            }

            item.RankPinned = true;
            item.UpdatedAt = clock.GetUtcNow();
            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = item.Id, UserId = id, ActorId = me.Id, Kind = PlanEventKind.Reprioritised, Changed = changed, At = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);

            var zone = await db.Users.Where(u => u.Id == id).Select(u => u.TimeZone).SingleAsync(ct);
            await planning.PlanAsync(id, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TeamLoadService.Zone(zone)).DateTime), ReplanMode.Week, ct);
            return Results.Ok(new PriorityDto(item.Id, item.Horizon, item.Rank));
        });
    }

    /// <summary>
    /// Open work the viewer gave this person, if the viewer manages them. Anything else is "not found", so the answer never
    /// tells a manager whether someone's own or private task exists.
    /// </summary>
    private static async Task<WorkItem?> GivenAsync(Actor me, KeptDbContext db, Guid personId, Guid taskId, CancellationToken ct)
    {
        if (personId == me.Id || !await me.CanSeePersonAsync(db, personId, ct))
        {
            return null;
        }

        return await db.WorkItems.SingleOrDefaultAsync(i => i.Id == taskId && i.OwnerId == personId && i.CreatedById == me.Id
            && !i.Private && i.Status == WorkStatus.Open, ct);
    }
}
