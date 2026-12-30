using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

/// <summary>Where a block goes: its new start and end, and whether Kept must keep it exactly there.</summary>
public sealed record BlockEdit(DateTimeOffset Start, DateTimeOffset End, bool Pinned = true);

/// <summary>
/// The block after the edit, the task's estimate when a resize changed it, and what a pinned block now sits on
/// (meetings, time off, other pinned blocks): allowed, but the person is told.
/// </summary>
public sealed record BlockEditDto(Guid Id, DateTimeOffset Start, DateTimeOffset End, bool Pinned, int? EffortSeconds, IReadOnlyList<OverlapDto> Overlaps, UndoDto? Undo = null);

/// <summary>
/// PUT /api/plan/blocks/{id}: the person moves or resizes one of their own blocks on the calendar (drag, or the
/// panel's start and length fields). A pinned block is the person's: the planner keeps it exactly there and plans
/// everything else around it; Pinned = false hands it back to Kept (it stays put until something displaces it, as
/// any planned block does). Resizing a task's only block sets the task's estimate to match (one block is the whole
/// task); resizing one part of a split task changes only that part, and the other parts absorb the difference.
/// The week (or both weeks, when a block moves across) is replanned before answering. Dropping a pinned block onto a
/// meeting, time off or another pinned block is allowed; the answer names what it overlaps.
/// </summary>
public sealed class BlockModule : IEndpointModule
{
    /// <summary>The longest block a drag can make: a working day.</summary>
    public const int MaxBlockMinutes = 12 * 60;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapPut("/api/plan/blocks/{id:guid}", async (Guid id, BlockEdit request, ClaimsPrincipal principal, UserManager<KeptUser> users,
            KeptDbContext db, PlanningService planning, PlanChangeService changes, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var block = await db.ScheduledBlocks.SingleOrDefaultAsync(b => b.Id == id && b.UserId == me.Id, ct);
            if (block is null)
            {
                return Results.NotFound();
            }

            var now = clock.GetUtcNow();
            request = request with { Start = request.Start.ToUniversalTime(), End = request.End.ToUniversalTime() };
            var minutes = (int)Math.Round((request.End - request.Start).TotalMinutes);
            var moves = request.Start != block.Start || request.End != block.End;
            var errors = new Dictionary<string, string[]>();
            if (minutes is < 5 or > MaxBlockMinutes)
            {
                errors["end"] = ["Keep a block between 5 minutes and 12 hours."];
            }
            else if (moves && block.Start < now)
            {
                errors["start"] = ["Work under way stays where it is; move what comes next."];
            }
            else if (moves && request.Start < now.AddMinutes(-1))
            {
                errors["start"] = ["Pick a time from now on."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var change = await changes.BeginAsync(me.Id, [block.Start, request.Start], block.WorkItemId, block.RecurringWorkId, ct: ct);
            int? effort = null;
            var oldMinutes = (int)Math.Round((block.End - block.Start).TotalMinutes);
            WorkItem? task = null;
            if (block.WorkItemId is { } taskId)
            {
                task = await db.WorkItems.SingleOrDefaultAsync(t => t.Id == taskId && t.OwnerId == me.Id, ct);
                if (task is not null && block.PartCount == 1 && minutes != oldMinutes)
                {
                    // One block is the whole task: its length is the estimate. An open commitment's estimate is what
                    // the plan uses for a committed task, so it moves with it.
                    var delta = (minutes - oldMinutes) * 60;
                    var commitment = await db.Commitments.Where(c => c.WorkItemId == taskId && c.State == CommitmentState.Open)
                        .OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
                    if (commitment is { EstimateSeconds: > 0 })
                    {
                        commitment.EstimateSeconds = Math.Clamp(commitment.EstimateSeconds + delta, 60, WorkItem.MaxEffortSeconds);
                    }

                    task.EffortSeconds = Math.Clamp(task.EffectiveEffortSeconds + delta, 60, WorkItem.MaxEffortSeconds);
                    task.UpdatedAt = now;
                    effort = task.EffortSeconds;
                    db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = task.Id, ActorId = me.Id, Kind = PlanEventKind.Updated, Changed = ["effortSeconds"] });
                }
            }

            if (moves && task is not null)
            {
                db.PlanEvents.Add(new PlanEvent
                {
                    OrgId = me.OrgId,
                    WorkItemId = task.Id,
                    ActorId = me.Id,
                    Kind = PlanEventKind.Moved,
                    Reason = request.Pinned ? "Placed here by hand." : "Put back by hand.",
                });
            }

            var first = await db.FirstDayAsync(me.Id, ct);
            var weeks = new[] { block.Start, request.Start }
                .Select(at => PlanningCalendar.WeekStart(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, me.TimeZone).DateTime), first))
                .Distinct().ToList();
            block.Start = request.Start;
            block.End = request.End;
            block.Pinned = request.Pinned;
            await db.SaveChangesAsync(ct);

            PlanOutcome? target = null;
            foreach (var week in weeks)
            {
                // The block's new week is planned last (or only): what it overlaps is read from that plan.
                target = await planning.PlanAsync(me.Id, week, ReplanMode.Week, ct);
            }

            var overlaps = block.Pinned && target is not null
                ? Overlaps.Find(block.Start, block.End, target.Inputs, Overlaps.Of(target.Plan), block.Id)
                : [];
            return Results.Ok(new BlockEditDto(block.Id, block.Start, block.End, block.Pinned, effort, overlaps, await changes.CompleteAsync(change, me, ct)));
        }).RequireAuthorization();
}
