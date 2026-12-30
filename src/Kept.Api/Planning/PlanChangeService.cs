using System.Text.Json;
using Kept.Api.Platform;
using Kept.Api.Tasks;
using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

/// <summary>
/// Offered with the answer to a change: undo it by <paramref name="Id"/>. <paramref name="Moved"/>: how many other things it
/// moved. <paramref name="PushedEarlier"/>: how many an earlier change of the same task moved that can still go back
/// (<paramref name="EarlierId"/>, with onlyPushed), for a task that was put in the way and has now moved on.
/// </summary>
public sealed record UndoDto(Guid Id, int Moved, Guid? EarlierId, int PushedEarlier);

/// <summary>Why something stayed where it is.</summary>
public enum UndoLeft
{
    /// <summary>Its old time is taken (a meeting, or other work).</summary>
    Taken = 0,

    /// <summary>Its old time has passed.</summary>
    Passed = 1,

    /// <summary>Moved, pinned, edited or answered since.</summary>
    MovedByHand = 2,

    /// <summary>Work on it has started.</summary>
    Started = 3,
}

/// <summary>Title is null when the caller may not see it (someone else's work).</summary>
public sealed record UndoLeftDto(string? Title, bool Recurring, UndoLeft Why);

/// <summary>What undo did: the changed work itself (dropped when it had just been added, or back where it was), how many others went back, and what stayed.</summary>
public sealed record UndoResultDto(string? Title, bool Dropped, bool SubjectBack, int PutBack, IReadOnlyList<UndoLeftDto> Left);

public enum UndoStatus
{
    Ok = 0,
    NotFound = 1,

    /// <summary>A task someone else gave them: they answer it (accept, pick a time, can't by then), undo doesn't make it go away.</summary>
    Given = 2,
}

/// <summary>
/// Records a change to someone's plan (<see cref="BeginAsync"/> before it, <see cref="CompleteAsync"/> once it is planned) and
/// undoes it on request: the old slots are written back and the weeks replanned, so the planner's own rule (keep a block where
/// it was) holds them there. Nothing goes back on its own.
/// </summary>
public sealed class PlanChangeService(KeptDbContext db, PlanningService planning, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>An old slot that began this recently still goes back whole: undo usually comes a minute or two after the change.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    private readonly record struct Key(Guid? TaskId, Guid? RecurringId);

    public sealed record Pending(Guid UserId, IReadOnlyList<DateOnly> Weeks, TimeZoneInfo Zone, Guid? TaskId, Guid? RecurringId, bool Added,
        IReadOnlyList<PlanChangeBlock> Before, PlanChangeTask? Task);

    /// <summary>
    /// The plan as it is, before a change to the weeks of <paramref name="at"/>. An added task's weeks (or with
    /// <paramref name="refresh"/>, this week) are brought up to date first, so what moved because the calendar changed isn't
    /// put down to this change.
    /// </summary>
    public async Task<Pending> BeginAsync(Guid userId, IEnumerable<DateTimeOffset> at, Guid? taskId, Guid? recurringId = null, bool added = false, bool refresh = false, CancellationToken ct = default)
    {
        var zoneId = await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).SingleAsync(ct);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var z) ? z : TimeZoneInfo.Utc;
        var first = await planning.FirstDayAsync(userId, ct);
        var weeks = at.Select(x => PlanningCalendar.WeekStart(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x, zone).DateTime), first)).Distinct().ToList();
        foreach (var week in added ? weeks : refresh ? weeks.Take(1) : [])
        {
            await planning.PlanAsync(userId, week, ReplanMode.Week, ct);
        }

        return new Pending(userId, weeks, zone, taskId, recurringId, added, await BlocksAsync(userId, weeks, zone, ct), added ? null : await TaskAsync(taskId, ct));
    }

    /// <summary>Saves the change now that it is planned, and says what undoing it would put back.</summary>
    public async Task<UndoDto> CompleteAsync(Pending p, Actor actor, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var after = await BlocksAsync(p.UserId, p.Weeks, p.Zone, ct);
        var pushed = Changed(p.Before, after).Where(k => k != new Key(p.TaskId, p.RecurringId)).ToList();
        var ids = pushed.Where(k => k.TaskId is not null).Select(k => k.TaskId!.Value).ToList();
        var notBefore = await db.WorkItems.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.NotBefore, ct);
        var state = new PlanChangeState(p.Weeks, p.Before, after, p.Task, await TaskAsync(p.TaskId, ct), notBefore);

        // The row serves Undo only: the person's older ones go as new ones come.
        var expired = now - UndoableChange.UndoableFor;
        await db.PlanChanges.Where(c => c.UserId == p.UserId && c.At < expired).ExecuteDeleteAsync(ct);
        var earlier = p.TaskId is null || p.Added ? null
            : await Undoable(actor, now).Where(c => c.WorkItemId == p.TaskId && c.UserId == p.UserId && c.Moved > 0).OrderBy(c => c.At).ThenBy(c => c.Id)
                .Select(c => new { c.Id, c.Moved }).FirstOrDefaultAsync(ct);
        var change = new UndoableChange
        {
            OrgId = actor.OrgId, UserId = p.UserId, ActorId = actor.Id, WorkItemId = p.TaskId, RecurringWorkId = p.TaskId is null ? p.RecurringId : null,
            Added = p.Added, Moved = pushed.Count, State = JsonSerializer.Serialize(state, Json), At = now,
        };
        db.PlanChanges.Add(change);
        await db.SaveChangesAsync(ct);
        return new UndoDto(change.Id, change.Moved, earlier?.Id, earlier?.Moved ?? 0);
    }

    /// <summary>
    /// The caller's own latest change; with a task, the latest one to it, theirs or in their plan. With
    /// <paramref name="onlyPushed"/>, the task's first change that moved other work: its "before" is from when nothing was pushed yet.
    /// </summary>
    public async Task<UndoableChange?> FindAsync(Actor me, Guid? taskId, bool onlyPushed, CancellationToken ct = default)
    {
        var mine = Undoable(me, clock.GetUtcNow());
        var latest = await mine.Where(c => taskId == null ? c.ActorId == me.Id : c.WorkItemId == taskId)
            .OrderByDescending(c => c.At).ThenByDescending(c => c.Id).FirstOrDefaultAsync(ct);
        return !onlyPushed || latest is null ? latest
            : await mine.Where(c => c.UserId == latest.UserId && c.WorkItemId == latest.WorkItemId && c.RecurringWorkId == latest.RecurringWorkId && c.Moved > 0)
                .OrderBy(c => c.At).ThenBy(c => c.Id).FirstOrDefaultAsync(ct);
    }

    private IQueryable<UndoableChange> Undoable(Actor me, DateTimeOffset now)
    {
        var since = now - UndoableChange.UndoableFor;
        return db.PlanChanges.AsNoTracking().Where(c => c.UndoneAt == null && c.At > since && (c.UserId == me.Id || c.ActorId == me.Id));
    }

    /// <summary>
    /// Puts the change back: its own work (unless <paramref name="onlyPushed"/>) and everything it pushed. What was moved by
    /// hand, pinned, answered or started since stays; so does what has lost its old time, and the answer names it.
    /// </summary>
    public async Task<(UndoStatus Status, UndoResultDto? Result)> UndoAsync(Actor me, Guid changeId, bool onlyPushed, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var change = await Undoable(me, now).SingleOrDefaultAsync(c => c.Id == changeId, ct);
        if (change is null)
        {
            return (UndoStatus.NotFound, null);
        }

        var item = change.WorkItemId is { } id ? await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id, ct) : null;
        // A manager who no longer manages, or work that has become private: not theirs to change any more.
        if (change.UserId != me.Id && (item is null || !me.CanEdit(item)))
        {
            return (UndoStatus.NotFound, null);
        }

        if (change.Added && !onlyPushed && change.ActorId != me.Id)
        {
            return (UndoStatus.Given, null);
        }

        var state = JsonSerializer.Deserialize<PlanChangeState>(change.State, Json)!;
        var subject = new Key(change.WorkItemId, change.RecurringWorkId);
        var zoneId = await db.Users.Where(u => u.Id == change.UserId).Select(u => u.TimeZone).SingleAsync(ct);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var z) ? z : TimeZoneInfo.Utc;
        var left = new Dictionary<Key, UndoLeft>();
        var back = new HashSet<Key>();
        var dropped = false;

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // The same lock as planning: no plan is written while the old slots go back.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({BitConverter.ToInt64(change.UserId.ToByteArray(), 0)})", ct);
            if (await db.PlanChanges.Where(c => c.Id == changeId && c.UndoneAt == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.UndoneAt, now), ct) == 0)
            {
                return (UndoStatus.NotFound, null);
            }

            var windows = Windows(state.Weeks, zone);
            var (from, to) = (windows.Min(w => w.Start), windows.Max(w => w.End));
            var rows = (await db.ScheduledBlocks.Where(b => b.UserId == change.UserId && b.End > now && b.End > from && b.Start < to).ToListAsync(ct))
                .Where(b => windows.Any(w => b.End > w.Start && b.Start < w.End)).ToList();
            var open = await db.WorkItems.AsNoTracking().Where(i => i.OwnerId == change.UserId && i.Status == WorkStatus.Open)
                .Select(i => new { i.Id, i.NotBefore }).ToDictionaryAsync(i => i.Id, i => i.NotBefore, ct);
            var recurring = (await db.RecurringWork.Where(r => r.OwnerId == change.UserId && r.Active).Select(r => r.Id).ToListAsync(ct)).ToHashSet();
            var clocked = (await db.TimeEntries.Where(e => e.UserId == change.UserId && (e.End == null || e.Start >= change.At)).Select(e => new { e.WorkItemId, e.RecurringWorkId }).ToListAsync(ct))
                .Select(e => new Key(e.WorkItemId, e.WorkItemId is null ? e.RecurringWorkId : null)).ToHashSet();

            List<ScheduledBlock> Of(Key k) => [.. rows.Where(b => KeyOf(b) == k)];
            // Started means someone started it: an urgent task is placed at "now", so the clock alone would count it as started at once.
            UndoLeft? Stays(Key k)
            {
                var mine = Of(k);
                if (clocked.Contains(k))
                {
                    return UndoLeft.Started;
                }

                var handled = mine.Any(b => b.Pinned && !state.After.Contains(Block(b)))
                    || (k != subject && k.TaskId is { } t && state.NotBefore.TryGetValue(t, out var was) && open.GetValueOrDefault(t) != was);
                return handled ? UndoLeft.MovedByHand : null;
            }

            // The changed work itself.
            var subjectOpen = subject.TaskId is { } s ? open.ContainsKey(s) : recurring.Contains(subject.RecurringId!.Value);
            if (!onlyPushed && subjectOpen)
            {
                if (Stays(subject) is { } why)
                {
                    left[subject] = why;
                }
                else if (item is not null && await TaskAsync(item.Id, ct) != state.TaskAfter)
                {
                    // Edited, moved again or accepted since.
                    left[subject] = UndoLeft.MovedByHand;
                }
                else if (change.Added)
                {
                    dropped = true;
                }
                else
                {
                    back.Add(subject);
                }
            }

            // What it pushed. Work that is done, dropped or gone by now has nothing to put back.
            foreach (var k in Changed(state.Before, state.After).Where(k => k != subject && state.Before.Any(b => KeyOf(b) == k)))
            {
                if (k.TaskId is { } t ? !open.ContainsKey(t) : !recurring.Contains(k.RecurringId!.Value))
                {
                    continue;
                }

                if (Same(Of(k).Select(Block), state.Before.Where(b => KeyOf(b) == k && b.End > now)))
                {
                    continue; // already back
                }

                if (Stays(k) is { } why)
                {
                    left[k] = why;
                }
                else
                {
                    back.Add(k);
                }
            }

            List<PlanChangeBlock> Old(Key k) => [.. state.Before.Where(b => KeyOf(b) == k)];
            foreach (var k in back.Where(k => Old(k).Any(o => o.Start < now - Grace && !Of(k).Any(b => Block(b) == o))).ToList())
            {
                back.Remove(k);
                left[k] = UndoLeft.Passed;
            }

            // An old slot is free when nothing that stays is on it. Something that can't go back stays too, which may take another's slot.
            var events = await db.CalendarEvents.AsNoTracking().Where(e => e.UserId == change.UserId && e.Kind != CalendarEventKind.Note && e.End > now && e.Start < to)
                .Select(e => new { e.Start, e.End }).ToListAsync(ct);
            for (var again = true; again;)
            {
                again = false;
                var staying = rows.Where(b => !back.Contains(KeyOf(b)) && !(dropped && KeyOf(b) == subject)).ToList();
                foreach (var k in back.ToList())
                {
                    // A pinned block may have been on a meeting by choice; Kept places the rest around them.
                    if (Old(k).Any(o => staying.Any(b => b.Start < o.End && b.End > o.Start) || (!o.Pinned && events.Any(e => e.Start < o.End && e.End > o.Start))))
                    {
                        back.Remove(k);
                        left[k] = UndoLeft.Taken;
                        again = true;
                    }
                }
            }

            foreach (var k in back)
            {
                var (mine, old) = (Of(k), Old(k));
                db.ScheduledBlocks.RemoveRange(mine.Where(b => !old.Contains(Block(b))));
                db.ScheduledBlocks.AddRange(old.Where(o => !mine.Any(b => Block(b) == o)).Select(o => new ScheduledBlock
                {
                    OrgId = change.OrgId, UserId = change.UserId, WorkItemId = o.TaskId, RecurringWorkId = o.RecurringId, Start = o.Start, End = o.End, Pinned = o.Pinned, PlannedAt = now,
                }));
                db.PlanEvents.Add(new PlanEvent
                {
                    OrgId = change.OrgId, UserId = change.UserId, ActorId = me.Id, WorkItemId = k.TaskId, RecurringWorkId = k.RecurringId, Kind = PlanEventKind.Undone,
                    CauseWorkItemId = k == subject ? null : change.WorkItemId, Before = Spans(mine.Select(Block)), After = Spans(old), At = now,
                });
            }

            if (item is not null && dropped)
            {
                item.Status = WorkStatus.Dropped;
                item.UpdatedAt = now;
                db.ScheduledBlocks.RemoveRange(await db.ScheduledBlocks.Where(b => b.WorkItemId == item.Id && b.End > now).ToListAsync(ct));
                db.PlanEvents.Add(new PlanEvent { OrgId = change.OrgId, UserId = change.UserId, ActorId = me.Id, WorkItemId = item.Id, Kind = PlanEventKind.Dropped, Reason = "Undone.", At = now });
            }
            else if (item is not null && back.Contains(subject) && state.TaskBefore is { } was)
            {
                await RestoreAsync(item, was, state.TaskAfter, now, ct);
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // A week nothing was planned in yet (a task moved to next week) is planned when it is opened, as ever.
        var touched = state.Before.Concat(state.After).ToList();
        foreach (var week in state.Weeks.Where(w => Windows([w], zone)[0] is var at && touched.Any(b => b.End > at.Start && b.Start < at.End)))
        {
            await planning.PlanAsync(change.UserId, week, ReplanMode.Week, ct);
        }

        // The planner has the last word (a constant or a changed estimate may need the room): say so when a block didn't stay.
        var final = await BlocksAsync(change.UserId, state.Weeks, zone, ct);
        foreach (var k in back.Where(k => !Same(final.Where(b => KeyOf(b) == k), state.Before.Where(b => KeyOf(b) == k && b.End > now))).ToList())
        {
            back.Remove(k);
            left[k] = UndoLeft.Taken;
        }

        return (UndoStatus.Ok, await ResultAsync(me, change, subject, dropped, back, left, ct));
    }

    private async Task<UndoResultDto> ResultAsync(Actor me, UndoableChange change, Key subject, bool dropped, HashSet<Key> back, Dictionary<Key, UndoLeft> left, CancellationToken ct)
    {
        var taskIds = left.Keys.Append(subject).Where(k => k.TaskId is not null).Select(k => k.TaskId!.Value).ToList();
        var recurringIds = left.Keys.Append(subject).Where(k => k.RecurringId is not null).Select(k => k.RecurringId!.Value).ToList();
        var own = change.UserId == me.Id;
        // Someone else's plan: only the titles of what the caller gave them, as in every answer about it.
        var tasks = await db.WorkItems.Where(i => taskIds.Contains(i.Id) && (own || i.CreatedById == me.Id || i.Id == change.WorkItemId)).ToDictionaryAsync(i => i.Id, i => i.Title, ct);
        var recurring = own ? await db.RecurringWork.Where(r => recurringIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Title, ct) : [];
        string? Title(Key k) => k.TaskId is { } t ? tasks.GetValueOrDefault(t) : recurring.GetValueOrDefault(k.RecurringId!.Value);
        return new UndoResultDto(Title(subject), dropped, back.Contains(subject), back.Count(k => k != subject),
            [.. left.OrderBy(l => l.Key != subject).Select(l => new UndoLeftDto(Title(l.Key), l.Key.TaskId is null, l.Value))]);
    }

    /// <summary>The task's fields as they were, and the promise the move had renegotiated.</summary>
    private async Task RestoreAsync(WorkItem item, PlanChangeTask was, PlanChangeTask? after, DateTimeOffset now, CancellationToken ct)
    {
        (item.NotBefore, item.TargetAt, item.DeadlineAt, item.EffortSeconds, item.UpdatedAt) = (was.NotBefore, was.TargetAt, was.DeadlineAt, was.EffortSeconds, now);
        if (was.CommitmentId is not { } id || await db.Commitments.SingleOrDefaultAsync(c => c.Id == id, ct) is not { } promise)
        {
            return;
        }

        if (after?.CommitmentId is { } newer && newer != id)
        {
            // One open promise per task: the renegotiated one goes before the first is open again.
            db.Commitments.RemoveRange(await db.Commitments.Where(c => c.Id == newer).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
            (promise.State, promise.ClosedAt) = (CommitmentState.Open, null);
        }

        promise.EstimateSeconds = was.CommitmentSeconds ?? promise.EstimateSeconds;
    }

    private async Task<PlanChangeTask?> TaskAsync(Guid? id, CancellationToken ct)
    {
        if (id is null || await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct) is not { } t)
        {
            return null;
        }

        var promise = await db.Commitments.AsNoTracking().Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).FirstOrDefaultAsync(ct);
        return new PlanChangeTask(t.NotBefore, t.TargetAt, t.DeadlineAt, t.EffortSeconds, promise?.Id, promise?.EstimateSeconds);
    }

    private static List<Interval> Windows(IEnumerable<DateOnly> weeks, TimeZoneInfo zone) =>
        [.. weeks.Select(w => PlanningCalendar.Days(w, 7, zone)).Select(d => new Interval(d[0].Start, d[^1].End))];

    /// <summary>The person's blocks in those weeks that aren't over yet.</summary>
    private async Task<IReadOnlyList<PlanChangeBlock>> BlocksAsync(Guid userId, IReadOnlyList<DateOnly> weeks, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var windows = Windows(weeks, zone);
        var (from, to) = (windows.Min(w => w.Start), windows.Max(w => w.End));
        return [.. (await db.ScheduledBlocks.AsNoTracking().Where(b => b.UserId == userId && b.End > now && b.End > from && b.Start < to).OrderBy(b => b.Start).ToListAsync(ct))
            .Where(b => windows.Any(w => b.End > w.Start && b.Start < w.End)).Select(Block)];
    }

    private static PlanChangeBlock Block(ScheduledBlock b) => new(b.WorkItemId, b.RecurringWorkId, b.Start.ToUniversalTime(), b.End.ToUniversalTime(), b.Pinned);

    private static Key KeyOf(ScheduledBlock b) => new(b.WorkItemId, b.RecurringWorkId);

    private static Key KeyOf(PlanChangeBlock b) => new(b.TaskId, b.RecurringId);

    private static bool Same(IEnumerable<PlanChangeBlock> a, IEnumerable<PlanChangeBlock> b) => a.ToHashSet().SetEquals(b);

    private static List<Key> Changed(IReadOnlyList<PlanChangeBlock> before, IReadOnlyList<PlanChangeBlock> after) =>
        [.. before.Concat(after).Select(KeyOf).Distinct().Where(k => !Same(before.Where(b => KeyOf(b) == k), after.Where(b => KeyOf(b) == k)))];

    private static string? Spans(IEnumerable<PlanChangeBlock> blocks)
    {
        var list = blocks.OrderBy(b => b.Start).Select(b => new { start = b.Start, end = b.End }).ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list, Json);
    }
}
