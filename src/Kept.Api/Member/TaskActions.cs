using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Tasks;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

public enum TaskActionStatus
{
    Ok = 0,
    NotFound = 1,
    Conflict = 2,
    Forbidden = 3,
    Invalid = 4,
}

public sealed record TaskActionResult<T>(TaskActionStatus Status, T? Value = default, Dictionary<string, string[]>? Errors = null)
{
    public bool Ok => Status == TaskActionStatus.Ok;

    public IResult ToHttp() => Status switch
    {
        TaskActionStatus.Ok => Results.Ok(Value),
        TaskActionStatus.NotFound => Results.NotFound(),
        TaskActionStatus.Conflict => Results.Conflict(),
        TaskActionStatus.Forbidden => Results.Forbid(),
        _ => Results.ValidationProblem(Errors ?? []),
    };
}

/// <summary>
/// The one-tap task actions — start, done, not done, move — as the task panel's endpoints and the check-in answers
/// (push buttons, Slack buttons) both run them: the same rules, the same plan events, the same replan.
/// </summary>
public static class TaskActions
{
    /// <summary>Starts the clock on the person's own open task (stopping whatever else was running) at <paramref name="now"/>.</summary>
    public static async Task<TaskActionResult<DateTimeOffset>> StartAsync(Actor me, Guid id, KeptDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id, ct);
        if (item is null)
        {
            return new(TaskActionStatus.NotFound);
        }

        if (item.Status != WorkStatus.Open)
        {
            return new(TaskActionStatus.Conflict);
        }

        var open = await db.TimeEntries.Where(e => e.UserId == me.Id && e.End == null).ToListAsync(ct);
        if (open.FirstOrDefault(e => e.WorkItemId == id) is { } running)
        {
            return new(TaskActionStatus.Ok, running.Start);
        }

        // One thing at a time: starting this stops whatever else was running.
        foreach (var entry in open)
        {
            entry.End = now;
        }

        db.TimeEntries.Add(new TimeEntry { OrgId = me.OrgId, UserId = me.Id, WorkItemId = id, Start = now, Source = TimeEntrySource.Prompt });
        db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Started, At = now });
        await db.SaveChangesAsync(ct);
        return new(TaskActionStatus.Ok, now);
    }

    /// <summary>Marks the task done, closing its clock and commitments. <paramref name="replan"/> false: the caller replans once after several.</summary>
    public static async Task<TaskActionResult<WorkItem>> DoneAsync(Actor me, Guid id, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct,
        bool replan = true)
    {
        var item = await me.FindVisibleTaskAsync(db, id);
        if (item is null)
        {
            return new(TaskActionStatus.NotFound);
        }

        if (!me.CanEdit(item))
        {
            return new(TaskActionStatus.Forbidden);
        }

        var now = clock.GetUtcNow();
        if (item.Status != WorkStatus.Done)
        {
            item.Status = WorkStatus.Done;
            item.CompletedAt = now;
            item.UpdatedAt = now;
            foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == id && e.End == null).ToListAsync(ct))
            {
                entry.End = now;
            }

            foreach (var commitment in await db.Commitments.Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).ToListAsync(ct))
            {
                commitment.State = commitment.DueAt >= now ? CommitmentState.Kept : CommitmentState.Missed;
                commitment.ClosedAt = now;
            }

            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = item.OwnerId, ActorId = me.Id, Kind = PlanEventKind.Completed, At = now });
            await db.SaveChangesAsync(ct);
            if (replan && item.OwnerId == me.Id)
            {
                await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
            }
        }

        return new(TaskActionStatus.Ok, item);
    }

    /// <summary>
    /// "Not done" at its slot: the time it had doesn't count as worked, and it goes back into the plan after that slot
    /// (or after <paramref name="notBefore"/>, for "skip today").
    /// </summary>
    public static async Task<TaskActionResult<WorkItem>> NotDoneAsync(Actor me, Guid id, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct,
        DateTimeOffset? notBefore = null)
    {
        var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
        if (item is null)
        {
            return new(TaskActionStatus.NotFound);
        }

        var now = clock.GetUtcNow();
        var current = await db.ScheduledBlocks
            .Where(b => b.UserId == me.Id && b.WorkItemId == id && b.Start <= now && b.End > now.AddHours(-12))
            .OrderByDescending(b => b.Start).FirstOrDefaultAsync(ct);
        var after = notBefore ?? (current is { } c && c.End > now ? c.End : now.AddMinutes(30));
        if (current is not null)
        {
            db.ScheduledBlocks.Remove(current);
        }

        foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == id && e.End == null).ToListAsync(ct))
        {
            entry.End = now;
        }

        item.NotBefore = after;
        item.UpdatedAt = now;
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.NotDone, At = now,
            Before = current is null ? null : MemberWork.Spans([new SpanDto(current.Start, current.End)]),
        });
        await db.SaveChangesAsync(ct);
        await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
        return new(TaskActionStatus.Ok, item);
    }

    /// <summary>
    /// Moves the task's remaining planned time to <see cref="MoveRequest.Start"/>, pinned there. Inside the window no
    /// reason is needed; past it a reason is required. <paramref name="extend"/>: the block may be longer than what is
    /// left planned ("need 30 more").
    /// </summary>
    public static async Task<TaskActionResult<MoveResultDto>> MoveAsync(Actor me, Guid id, MoveRequest request, KeptDbContext db, PlanningService planning, TimeProvider clock,
        CancellationToken ct, bool extend = false)
    {
        var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
        if (item is null)
        {
            return new(TaskActionStatus.NotFound);
        }

        var now = clock.GetUtcNow();
        var start = request.Start.ToUniversalTime();
        if (start < now.AddMinutes(-1) || start > now.AddDays(60) || request.Minutes is < 1 or > 24 * 60)
        {
            return new(TaskActionStatus.Invalid, Errors: new() { ["start"] = ["Pick a time from now up to 60 days ahead."] });
        }

        var blocks = await db.ScheduledBlocks.Where(b => b.UserId == me.Id && b.WorkItemId == id && b.End > now).OrderBy(b => b.Start).ToListAsync(ct);
        var planned = blocks.Sum(b => (int)((b.End - (b.Start > now ? b.Start : now)).TotalMinutes));
        var remaining = planned > 0 ? planned : (int)Math.Ceiling(item.EffectiveEffortSeconds / 60.0);
        var minutes = extend && request.Minutes is { } wanted ? wanted : Math.Max(1, Math.Min(remaining, request.Minutes ?? remaining));
        var end = start.AddMinutes(minutes);

        var commitment = await db.Commitments.Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        var windowEnd = MoveReasons.WindowEnd(item.DeadlineAt, commitment?.DueAt);
        var pastWindow = MoveReasons.IsPastWindow(end, windowEnd);
        var code = string.IsNullOrWhiteSpace(request.ReasonCode) ? null : request.ReasonCode;
        if (MoveReasons.Validate(pastWindow, code, request.Note) is { } problem)
        {
            return new(TaskActionStatus.Invalid, Errors: new() { ["reasonCode"] = [problem] });
        }

        var before = blocks.Select(b => new SpanDto(b.Start, b.End)).ToList();
        foreach (var b in blocks)
        {
            if (b.Start < now)
            {
                b.End = now; // the part already under way stays as it was
            }
            else
            {
                db.ScheduledBlocks.Remove(b);
            }
        }

        // Placed by hand: the scheduler keeps it there, and plans anything left over after it.
        db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = me.OrgId, UserId = me.Id, WorkItemId = id, Start = start, End = end, Pinned = true, PlannedAt = now });
        item.NotBefore = start;
        item.UpdatedAt = now;

        if (commitment is not null && end > commitment.DueAt)
        {
            commitment.State = CommitmentState.Renegotiated;
            commitment.ClosedAt = now;
            db.Commitments.Add(new Commitment { OrgId = me.OrgId, WorkItemId = id, CommittedById = me.Id, DueAt = end, EstimateSeconds = commitment.EstimateSeconds, State = CommitmentState.Open, CreatedAt = now });
        }

        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = me.OrgId,
            WorkItemId = id,
            UserId = me.Id,
            ActorId = me.Id,
            Kind = pastWindow ? PlanEventKind.MovedPastWindow : PlanEventKind.Moved,
            ReasonCode = code,
            Reason = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            Before = MemberWork.Spans(before),
            After = MemberWork.Spans([new SpanDto(start, end)]),
            At = now,
        });
        await db.SaveChangesAsync(ct);
        await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock), MemberWork.LocalDate(start, me.TimeZone));
        return new(TaskActionStatus.Ok, new MoveResultDto(pastWindow, windowEnd, new SpanDto(start, end)));
    }
}
