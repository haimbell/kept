using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

/// <summary>
/// Tasks someone gave a person, and the <see cref="TimeFrame"/> each has to fit. The planner places such a task inside
/// its frame or not at all; when it can't, a <see cref="FrameMiss"/> asks whoever gave it, once per task.
/// </summary>
internal static class TimeFrames
{
    /// <summary>How many weeks ahead a slot is looked for.</summary>
    public const int WeeksAhead = 8;

    /// <summary>
    /// Given by a person to someone else. Policy work has its own clock (EscalationService), a routine's cycles come from
    /// a job, and private work is its owner's alone.
    /// </summary>
    public static IQueryable<WorkItem> Given(KeptDbContext db) => db.WorkItems.Where(i => i.Status == WorkStatus.Open && i.OwnerId != null
        && i.CreatedById != i.OwnerId && i.TriggerEventId == null && i.RoutineId == null && !i.Private);

    private static bool IsGiven(WorkItem i) => i.OwnerId is { } owner && i.CreatedById != owner && i.TriggerEventId is null && i.RoutineId is null && !i.Private;

    /// <summary>
    /// The frame of each given task. Work already under way (<paramref name="started"/>) has none: its time came, and
    /// what is left of it is planned as it always was. A missed frame stays the missed one until someone changes the task's dates.
    /// </summary>
    public static async Task<Dictionary<Guid, DateTimeOffset>> OfAsync(KeptDbContext db, IReadOnlyList<WorkItem> tasks, IReadOnlyDictionary<Guid, Commitment> commitments,
        IReadOnlySet<Guid> started, DateTimeOffset now, DayOfWeek firstDay, TimeZoneInfo zone, CancellationToken ct)
    {
        var given = tasks.Where(t => IsGiven(t) && !started.Contains(t.Id)).ToList();
        var frames = new Dictionary<Guid, DateTimeOffset>();
        if (given.Count == 0)
        {
            return frames;
        }

        var ids = given.Select(t => t.Id).ToList();
        var misses = await db.FrameMisses.AsNoTracking().Where(m => ids.Contains(m.WorkItemId) && m.AnsweredAt == null).ToDictionaryAsync(m => m.WorkItemId, ct);
        foreach (var task in given)
        {
            var due = commitments.GetValueOrDefault(task.Id)?.DueAt;
            if (misses.GetValueOrDefault(task.Id) is { ClearedAt: null } miss && miss.OwnerId == task.OwnerId && miss.Basis == TimeFrame.Basis(task, due))
            {
                frames[task.Id] = miss.FrameEnd;
            }
            else if (TimeFrame.EndOf(task, due, now, firstDay, zone) is { } end)
            {
                frames[task.Id] = end;
            }
        }

        return frames;
    }

    /// <summary>
    /// After a week is planned: asks about given tasks that didn't fit their frame, and takes back the question when one
    /// fits after all. Runs in the plan's transaction, under the person's planning lock, so a task never gets two.
    /// </summary>
    public static async Task RecordAsync(KeptDbContext db, PlanningService planning, IScheduler scheduler, PlanInputs inputs, SchedulePlan plan, DateTimeOffset now, CancellationToken ct)
    {
        var ownerId = inputs.User.Id;
        var window = new Interval(inputs.Request.WindowStart, inputs.Request.WindowEnd);
        var open = await db.FrameMisses.Where(m => m.AnsweredAt == null && db.WorkItems.Any(i => i.Id == m.WorkItemId && i.OwnerId == ownerId)).ToListAsync(ct);

        // Handed to someone else since: that question is over, and theirs is a new one.
        foreach (var old in open.Where(m => m.OwnerId != ownerId))
        {
            old.AnsweredAt = now;
            old.ClearedAt ??= now;
        }

        // Dates changed so that no frame is left, or work started.
        foreach (var gone in open.Where(m => m.AnsweredAt is null && m.ClearedAt is null && !inputs.Frames.ContainsKey(m.WorkItemId)))
        {
            gone.ClearedAt = now;
        }

        await db.SaveChangesAsync(ct);

        var unplaced = plan.Report.NotFitted.Where(n => n.TaskId is not null).ToDictionary(n => n.TaskId!.Value, n => n.Reason);
        foreach (var task in inputs.Request.Tasks.Where(t => t.Within is not null))
        {
            var item = inputs.Tasks[task.Id];
            var from = TimeFrame.StartOf(item, now);
            if (from < window.Start || from >= window.End)
            {
                continue; // judged by the week its frame starts in
            }

            var miss = open.FirstOrDefault(m => m.WorkItemId == item.Id && m.AnsweredAt is null);
            var end = task.Within!.Value;
            if (unplaced.TryGetValue(item.Id, out var why) && why == NotFittedReason.WaitingOnDependency)
            {
                continue;
            }

            // A frame that runs on past this week: a later week may still have room before it ends.
            var fits = !unplaced.ContainsKey(item.Id)
                || (end > window.End && await FirstSlotAsync(planning, ownerId, task, from, inputs.Zone, ct) is { } later && later.End <= end);
            if (fits)
            {
                if (miss is { ClearedAt: null })
                {
                    miss.ClearedAt = now;
                }

                continue;
            }

            var basis = TimeFrame.Basis(item, inputs.Commitments.GetValueOrDefault(item.Id)?.DueAt);
            if (miss is { ClearedAt: null } && miss.Basis == basis && !Stale(miss, inputs.Events, now))
            {
                continue;
            }

            if (miss is null)
            {
                miss = new FrameMiss { OrgId = item.OrgId, WorkItemId = item.Id, UserId = item.CreatedById, OwnerId = ownerId, Basis = basis, CreatedAt = now };
                db.FrameMisses.Add(miss);
            }

            miss.Basis = basis;
            miss.FrameEnd = end;
            miss.ClearedAt = null;
            miss.CheckedAt = now;
            miss.AwayUntil = await AwayUntilAsync(planning, scheduler, inputs, task, from, end, ct);
            miss.Reason = miss.AwayUntil is null ? FrameMissReason.NoRoom : FrameMissReason.Away;
            var slot = await FirstSlotAsync(planning, ownerId, task, end > now ? end : now, inputs.Zone, ct);
            miss.SuggestedStart = slot?.Start;
            miss.SuggestedEnd = slot?.End;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The suggested date has passed or the person is off then now; with none found, it is looked for again every hour.</summary>
    private static bool Stale(FrameMiss miss, IEnumerable<CalendarEvent> events, DateTimeOffset now) => miss.SuggestedStart is { } start
        ? start <= now || events.Any(e => e.Kind.IsOff() && e.Start < miss.SuggestedEnd && e.End > start)
        : miss.CheckedAt < now.AddHours(-1);

    /// <summary>The first slot for the whole task from then on, planned with the rest of the person's work, or null.</summary>
    private static async Task<Interval?> FirstSlotAsync(PlanningService planning, Guid userId, SchedTask task, DateTimeOffset from, TimeZoneInfo zone, CancellationToken ct)
    {
        var candidate = task with { Within = null, TargetAt = null, DeadlineAt = null, TimeClass = TimeClass.Flexible, NotBefore = from };
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        for (var week = 0; week < WeeksAhead; week++)
        {
            var (_, fit) = await planning.FitAsync(userId, day.AddDays(7 * week), candidate, ct);
            if (fit.MissingMinutes == 0 && fit.Placement.Count > 0)
            {
                return new Interval(fit.Placement.Min(p => p.Start), fit.Placement.Max(p => p.End));
            }
        }

        return null;
    }

    /// <summary>When time off is why it doesn't fit (without it, it would): the first day the person works again. Otherwise null.</summary>
    private static async Task<DateOnly?> AwayUntilAsync(PlanningService planning, IScheduler scheduler, PlanInputs inputs, SchedTask task, DateTimeOffset from, DateTimeOffset end, CancellationToken ct)
    {
        var off = inputs.Events.Where(e => e.Kind.IsOff() && e.End > from && e.Start < end).ToList();
        if (off.Count == 0)
        {
            return null;
        }

        var ids = off.Select(e => e.Id).ToHashSet();
        var there = scheduler.Plan(inputs.Request with { Events = [.. inputs.Request.Events.Where(e => !ids.Contains(e.Id))] });
        if (there.Report.NotFitted.Any(n => n.TaskId == task.Id))
        {
            return null;
        }

        var after = off.Max(e => e.End);
        for (var week = 0; week < WeeksAhead; week++)
        {
            var w = week == 0 ? inputs : await planning.LoadAsync(inputs.User.Id, inputs.WeekStart.AddDays(7 * week), ReplanMode.Week, ct);
            var back = IntervalMath.Subtract(w.Working, w.Events.Where(e => e.Kind.IsOff()).Select(e => new Interval(e.Start, e.End)))
                .Where(i => i.End > after).OrderBy(i => i.Start).Select(i => (DateTimeOffset?)(i.Start > after ? i.Start : after)).FirstOrDefault();
            if (back is { } at)
            {
                return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, inputs.Zone).DateTime);
            }
        }

        return null;
    }
}
