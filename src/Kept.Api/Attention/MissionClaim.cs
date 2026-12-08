using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

public enum ClaimOutcome
{
    Claimed = 0,
    NotFound = 1,

    /// <summary>Someone owns it already (or it is closed): first claim won.</summary>
    Taken = 2,

    /// <summary>The claimer has no room for it in its window.</summary>
    NoRoom = 3,
}

public sealed record ClaimResult(ClaimOutcome Outcome, FitSummaryDto? Fit);

/// <summary>
/// The one claiming rule, for every way of claiming (Needs attention, the tasks API): only someone with room in the
/// mission's window may take it (once the window has passed, room from now), and the first claim wins. The claimer's plan is replanned.
/// </summary>
public static class MissionClaim
{
    public static async Task<ClaimResult> ClaimAsync(KeptDbContext db, PlanningService planning, Actor me, Guid id, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var item = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
        {
            return new ClaimResult(ClaimOutcome.NotFound, null);
        }

        if (item.OwnerId is not null || item.Status != WorkStatus.Open)
        {
            return new ClaimResult(ClaimOutcome.Taken, null);
        }

        // Capacity first: only someone with room in the window (or, once it has passed, from now) may take it.
        var fit = await MemberWork.FitAsync(planning, me.Id, me.Today(clock), MemberWork.ClaimCandidate(item, now), ct);
        if (!fit.Fits)
        {
            return new ClaimResult(ClaimOutcome.NoRoom, fit);
        }

        // First claim wins: the update only lands while nobody owns it.
        var claimed = await db.WorkItems.Where(i => i.Id == id && i.OwnerId == null && i.Status == WorkStatus.Open)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.OwnerId, me.Id).SetProperty(i => i.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            return new ClaimResult(ClaimOutcome.Taken, null);
        }

        db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Claimed, At = now });
        await db.SaveChangesAsync(ct);
        await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
        return new ClaimResult(ClaimOutcome.Claimed, fit);
    }
}
