using System.Text.Json;
using Kept.Api.Attention;
using Kept.Api.Platform;
using Kept.Core.Calendar;
using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

/// <summary>Everything loaded for one person's planning week, plus the scheduler's request built from it.</summary>
public sealed class PlanInputs
{
    public required KeptUser User { get; init; }
    public required Organisation Org { get; init; }
    public required TimeZoneInfo Zone { get; init; }
    public required DateOnly WeekStart { get; init; }
    public required IReadOnlyList<PlanDay> Days { get; init; }
    public required IReadOnlyList<Interval> Working { get; init; }
    public required ScheduleRequest Request { get; init; }
    public required Dictionary<Guid, WorkItem> Tasks { get; init; }
    public required Dictionary<Guid, RecurringWork> Recurring { get; init; }
    public required List<CalendarEvent> Events { get; init; }
    public required Dictionary<Guid, Constant> Constants { get; init; }
    public required Dictionary<Guid, Context> Contexts { get; init; }
    public required List<ScheduledBlock> Blocks { get; init; }

    /// <summary>Tasks someone gave the person that wait for their reply (and aren't urgent): their time is held, tentatively.</summary>
    public IReadOnlySet<Guid> Tentative { get; init; } = new HashSet<Guid>();

    /// <summary>Tasks someone else gave the person, and by when each has to be placed (<see cref="TimeFrames"/>).</summary>
    public IReadOnlyDictionary<Guid, DateTimeOffset> Frames { get; init; } = new Dictionary<Guid, DateTimeOffset>();

    public IReadOnlyDictionary<Guid, Commitment> Commitments { get; init; } = new Dictionary<Guid, Commitment>();
}

public sealed record PlanOutcome(PlanInputs Inputs, SchedulePlan Plan);

public enum ReplanMode
{
    /// <summary>The whole week from now on.</summary>
    Week = 0,

    /// <summary>A trigger arrived mid-day: deadline-bound work for the rest of today only.</summary>
    Interrupt = 1,

    /// <summary>"Replan week": the whole week from now on, placed afresh; only pinned blocks and work under way stay.</summary>
    Reflow = 2,
}

/// <summary>
/// Loads a person's week, runs <see cref="IScheduler"/> and saves the result: blocks that changed are
/// replaced and every move gets a <see cref="PlanEvent"/> with its cause. Used by the planning endpoints,
/// and meant for MCP tools and background jobs too (set <c>ICurrentOrg</c> first outside a request).
/// </summary>
public sealed class PlanningService(KeptDbContext db, IScheduler scheduler, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What an open task past its estimate still gets, each time the plan is made, until it's done.</summary>
    public const int OverrunMinutes = 15;

    /// <summary>Plans the week containing <paramref name="date"/> and saves it. Runs one at a time per person.</summary>
    public async Task<PlanOutcome> PlanAsync(Guid userId, DateOnly date, ReplanMode mode = ReplanMode.Week, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialise planning per person so two requests never write competing plans.
        var lockKey = BitConverter.ToInt64(userId.ToByteArray(), 0);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({lockKey})", ct);
        await ReopenWaitingAsync(userId, ct);

        var inputs = await LoadAsync(userId, date, mode, ct);
        var plan = await SaveAsync(inputs, scheduler.Plan(inputs.Request), ct);
        if (mode != ReplanMode.Interrupt)
        {
            // An interrupt plans only the rest of today, so it can't tell whether a task fits its week.
            await TimeFrames.RecordAsync(db, this, scheduler, inputs, plan, clock.GetUtcNow(), ct);
        }

        await tx.CommitAsync(ct);
        return new PlanOutcome(inputs, plan);
    }

    /// <summary>Waiting tasks whose check-back time has come are open again, and planned with the rest.</summary>
    private async Task ReopenWaitingAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.WorkItems.Where(i => i.OwnerId == userId && i.Status == WorkStatus.Waiting && i.WaitingUntil != null && i.WaitingUntil <= now).ToListAsync(ct);
        foreach (var item in due)
        {
            item.Status = WorkStatus.Open;
            item.WaitingUntil = null;
            item.UpdatedAt = now;
            db.PlanEvents.Add(new PlanEvent { OrgId = item.OrgId, WorkItemId = item.Id, UserId = userId, Kind = PlanEventKind.Reopened, Reason = "Time to check back", At = now });
        }

        if (due.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The day the person's weeks start on (<see cref="WeekStarts"/>).</summary>
    public Task<DayOfWeek> FirstDayAsync(Guid userId, CancellationToken ct = default) => db.FirstDayAsync(userId, ct);

    /// <summary>Dry run for a candidate task on someone's week: nothing is saved.</summary>
    public async Task<(PlanInputs Inputs, FitResult Fit)> FitAsync(Guid userId, DateOnly date, SchedTask candidate, CancellationToken ct = default)
    {
        var inputs = await LoadAsync(userId, date, ReplanMode.Week, ct);
        return (inputs, scheduler.Fit(inputs.Request, candidate));
    }

    public async Task<PlanInputs> LoadAsync(Guid userId, DateOnly date, ReplanMode mode, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, ct);
        var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == user.OrgId, ct);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(user.TimeZone, out var z) ? z : TimeZoneInfo.Utc;

        var weekStart = PlanningCalendar.WeekStart(date, user.WeekStartsOn ?? org.FirstDay());
        var days = PlanningCalendar.Days(weekStart, 7, zone);
        var window = new Interval(days[0].Start, days[^1].End);

        var periods = (await db.WorkingHours.AsNoTracking().Where(h => h.UserId == userId).Select(h => h.Periods).SingleOrDefaultAsync(ct))
                      ?? org.Week();
        var working = PlanningCalendar.Working(periods, days, zone);

        // Two calendars (work and personal) may both hold the same meeting: it is planned around, and shown, once.
        var events = (await db.CalendarEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.End > window.Start && e.Start < window.End)
            .OrderBy(e => e.Start).ThenBy(e => e.Id).ToListAsync(ct))
            .DistinctBy(e => (e.Start, e.End, e.AllDay, e.Kind, e.Title.Trim().ToLowerInvariant())).ToList();
        // The same holiday from their own calendar shows once, as Kept's public holiday.
        events = PublicHolidayRules.KeptWins(events);

        var teamIds = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => m.TeamId).ToListAsync(ct);
        var constants = await db.Constants.AsNoTracking()
            .Where(c => c.OwnerId == userId || (c.TeamId != null && teamIds.Contains(c.TeamId.Value)))
            .ToListAsync(ct);

        var tasks = await db.WorkItems.AsNoTracking()
            .Where(i => i.OwnerId == userId && i.Status == WorkStatus.Open)
            .ToListAsync(ct);
        var taskIds = tasks.Select(t => t.Id).ToList();
        var recurring = await db.RecurringWork.AsNoTracking().Where(r => r.OwnerId == userId && r.Active).ToListAsync(ct);
        var recurringIds = recurring.Select(r => r.Id).ToList();

        var blocks = await db.ScheduledBlocks
            .Where(b => b.UserId == userId && b.End > window.Start && b.Start < window.End)
            .OrderBy(b => b.Start).ToListAsync(ct);

        // What is already done: time entries, or the planned blocks that already passed, whichever is more.
        var pastBlocks = await db.ScheduledBlocks.AsNoTracking()
            .Where(b => b.UserId == userId && b.Start < now && ((b.WorkItemId != null && taskIds.Contains(b.WorkItemId.Value)) || (b.RecurringWorkId != null && recurringIds.Contains(b.RecurringWorkId.Value))))
            .Select(b => new { b.WorkItemId, b.RecurringWorkId, b.Start, b.End })
            .ToListAsync(ct);
        var entries = await db.TimeEntries.AsNoTracking()
            .Where(e => e.UserId == userId && ((e.WorkItemId != null && taskIds.Contains(e.WorkItemId.Value)) || (e.RecurringWorkId != null && recurringIds.Contains(e.RecurringWorkId.Value))))
            .Select(e => new { e.WorkItemId, e.RecurringWorkId, e.Start, e.End })
            .ToListAsync(ct);
        int Minutes(DateTimeOffset start, DateTimeOffset end, DateTimeOffset? from = null)
        {
            var s = from is { } f && f > start ? f : start;
            var e = end < now ? end : now;
            return e > s ? (int)(e - s).TotalMinutes : 0;
        }

        // A task's block from an earlier day that nobody logged time on wasn't worked: only today's passed blocks count
        // as done without a clock, so the plan doesn't jump around during the day.
        var localNow = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var todayStart = new DateTimeOffset(localNow.Date, zone.GetUtcOffset(localNow.Date));
        int DoneOnTask(Guid id) => Math.Max(
            entries.Where(e => e.WorkItemId == id).Sum(e => Minutes(e.Start, e.End ?? now)),
            pastBlocks.Where(b => b.WorkItemId == id && b.Start >= todayStart).Sum(b => Minutes(b.Start, b.End)));
        var running = entries.Where(e => e.End == null && e.WorkItemId != null).Select(e => e.WorkItemId!.Value).ToHashSet();
        int DoneOnRecurring(Guid id, DateTimeOffset since) => Math.Max(
            entries.Where(e => e.RecurringWorkId == id).Sum(e => Minutes(e.Start, e.End ?? now, since)),
            pastBlocks.Where(b => b.RecurringWorkId == id).Sum(b => Minutes(b.Start, b.End, since)));

        var commitments = await db.Commitments.AsNoTracking()
            .Where(c => taskIds.Contains(c.WorkItemId) && c.State == CommitmentState.Open)
            .ToListAsync(ct);
        var commitmentByTask = commitments.GroupBy(c => c.WorkItemId).ToDictionary(g => g.Key, g => g.OrderBy(c => c.CreatedAt).First());

        // Waiting for the person's reply: planned like any task, so its time is held, but shown as tentative until they answer.
        var tentative = (await AttentionItems.Tentative(db, new Actor(userId, user.OrgId, user.TimeZone, IsManager: false, IsAdmin: false))
            .Select(i => i.Id).ToListAsync(ct)).ToHashSet();

        var contexts = await db.Contexts.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var overrides = await db.UserContextSettings.AsNoTracking().Where(s => s.UserId == userId).ToListAsync(ct);
        var switchCosts = contexts.Values.ToDictionary(c => c.Id, c => c.SwitchCostMinutes);
        foreach (var o in overrides)
        {
            switchCosts[o.ContextId] = o.SwitchCostMinutes;
        }

        // Work somebody gave the person is placed inside its time frame or not at all. Started: time was logged on it, or its slot was today.
        var started = entries.Where(e => e.WorkItemId != null).Select(e => e.WorkItemId!.Value)
            .Concat(pastBlocks.Where(b => b.WorkItemId != null && b.Start >= todayStart).Select(b => b.WorkItemId!.Value)).ToHashSet();
        var frames = await TimeFrames.OfAsync(db, tasks, commitmentByTask, started, now, user.WeekStartsOn ?? org.FirstDay(), zone, ct);

        // A frame that is over before this week, or starts after it, is not this week's: planning it here would place it late, or report it missing.
        bool Elsewhere(WorkItem t) => frames.TryGetValue(t.Id, out var end)
            && ((window.Start > now && end <= window.Start) || TimeFrame.StartOf(t, now) >= window.End);

        var schedTasks = tasks.Where(t => !Elsewhere(t)).Select(t =>
        {
            var commitment = commitmentByTask.GetValueOrDefault(t.Id);
            var effort = commitment?.EstimateSeconds > 0 ? commitment.EstimateSeconds : t.EffectiveEffortSeconds;
            var target = t.TargetAt ?? commitment?.DueAt;
            var estimate = (int)Math.Ceiling(effort / 60.0);
            return new SchedTask
            {
                Id = t.Id,
                // A commitment with a due time is deadline-bound work (plan, step 3).
                TimeClass = commitment is not null || t.TimeClass == TimeClass.DeadlineBound ? TimeClass.DeadlineBound : TimeClass.Flexible,
                // Open is never finished: past its estimate it still gets a short block until the person says done.
                RemainingMinutes = Math.Max(Math.Min(OverrunMinutes, estimate), estimate - DoneOnTask(t.Id)),
                Running = running.Contains(t.Id),
                MinBlockMinutes = t.MinBlockMinutes,
                Splittable = t.Splittable,
                ContextId = t.ContextId,
                Horizon = t.Horizon,
                Rank = t.Rank,
                TargetAt = target,
                DeadlineAt = t.DeadlineAt,
                NotBefore = t.NotBefore,
                DependsOn = t.DependsOn,
                CommittedAt = commitment?.CreatedAt,
                CreatedAt = t.CreatedAt,
                Within = frames.TryGetValue(t.Id, out var within) ? within : null,
            };
        }).ToList();

        var schedRecurring = recurring.Select(r =>
        {
            // Monthly budgets are planned as this week's share of the month.
            var share = r.Cadence == Cadence.Weekly ? 1.0 : 7.0 / DateTime.DaysInMonth(weekStart.Year, weekStart.Month);
            var used = DoneOnRecurring(r.Id, window.Start);
            int Left(int budget) => Math.Max(0, (int)Math.Round(budget * share) - used);
            return new SchedRecurring
            {
                Id = r.Id,
                MinMinutes = Left(r.MinMinutes),
                TargetMinutes = Left(r.TargetMinutes),
                MaxMinutes = Left(r.MaxMinutes),
                ContextId = r.ContextId,
                Horizon = r.Horizon,
                Rank = r.Rank,
                MinBlockMinutes = r.MinBlockMinutes,
            };
        }).ToList();

        var todayEnd = days.FirstOrDefault(d => d.Start <= now && now < d.End)?.End;
        var request = new ScheduleRequest
        {
            WindowStart = window.Start,
            WindowEnd = window.End,
            Now = now,
            ReplanUntil = mode == ReplanMode.Interrupt ? todayEnd ?? now : null,
            Interrupt = mode == ReplanMode.Interrupt,
            Reflow = mode == ReplanMode.Reflow,
            Days = days,
            WorkingTime = working,
            Events = [.. events.Select(e => new SchedEvent(e.Id, e.Start, e.End, e.Kind, e.Audience))],
            Constants = PlanningCalendar.Constants(constants, days, working, zone),
            Tasks = schedTasks,
            Recurring = schedRecurring,
            Existing = [.. blocks.Select(b => new ExistingBlock(b.Id, b.WorkItemId, b.RecurringWorkId, b.Start, b.End, b.Pinned))],
            SwitchCosts = switchCosts,
            Settings = new ScheduleSettings { DefaultSwitchMinutes = org.DefaultSwitchCostMinutes },
        };

        return new PlanInputs
        {
            User = user,
            Org = org,
            Zone = zone,
            WeekStart = weekStart,
            Days = days,
            Working = working,
            Request = request,
            Tasks = tasks.ToDictionary(t => t.Id),
            Recurring = recurring.ToDictionary(r => r.Id),
            Events = events,
            Constants = constants.ToDictionary(c => c.Id),
            Contexts = contexts,
            Blocks = blocks,
            Tentative = tentative,
            Frames = frames,
            Commitments = commitmentByTask,
        };
    }

    /// <summary>Saves the plan and returns it with every block's saved id, new blocks included, so the views can address them.</summary>
    private async Task<SchedulePlan> SaveAsync(PlanInputs inputs, SchedulePlan plan, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var existing = inputs.Blocks.ToDictionary(b => b.Id);
        var keep = new HashSet<Guid>();
        var saved = new List<PlannedBlock>();
        foreach (var b in plan.Blocks)
        {
            if (b.ExistingId is { } id && existing.TryGetValue(id, out var row))
            {
                keep.Add(id);
                if (row.Part != b.Part || row.PartCount != b.PartCount)
                {
                    row.Part = b.Part;
                    row.PartCount = b.PartCount;
                }

                saved.Add(b);
                continue;
            }

            var added = new ScheduledBlock
            {
                OrgId = inputs.User.OrgId,
                UserId = inputs.User.Id,
                WorkItemId = b.TaskId,
                RecurringWorkId = b.TaskId is null ? b.RecurringId : null,
                Start = b.Start,
                End = b.End,
                Pinned = b.Pinned,
                Part = b.Part,
                PartCount = b.PartCount,
                PlannedAt = now,
            };
            db.ScheduledBlocks.Add(added);
            saved.Add(b with { ExistingId = added.Id });
        }

        db.ScheduledBlocks.RemoveRange(inputs.Blocks.Where(b => !keep.Contains(b.Id)));

        foreach (var move in plan.Report.Moves)
        {
            db.PlanEvents.Add(new PlanEvent
            {
                OrgId = inputs.User.OrgId,
                UserId = inputs.User.Id,
                WorkItemId = move.TaskId,
                RecurringWorkId = move.TaskId is null ? move.RecurringId : null,
                Kind = move.Kind switch
                {
                    MoveKind.Added => PlanEventKind.Scheduled,
                    MoveKind.Split => PlanEventKind.Split,
                    MoveKind.Shrunk => PlanEventKind.Shrunk,
                    MoveKind.Unscheduled => PlanEventKind.Unscheduled,
                    _ => PlanEventKind.Moved,
                },
                Reason = PlanText.Reason(move, inputs),
                CauseWorkItemId = move.CauseTaskId,
                Before = move.Before.Count == 0 ? null : JsonSerializer.Serialize(move.Before.Select(i => new { start = i.Start, end = i.End }), Json),
                After = move.After.Count == 0 ? null : JsonSerializer.Serialize(move.After.Select(i => new { start = i.Start, end = i.End }), Json),
                At = now,
            });
        }

        await db.SaveChangesAsync(ct);
        return plan with { Blocks = saved };
    }
}

/// <summary>Plain-English reasons for the PlanEvent log ("pushed by the higher-priority task X"). The UI localises from the codes.</summary>
public static class PlanText
{
    public static string Reason(PlanMove move, PlanInputs inputs)
    {
        string Title(Guid? id) => id is { } t && inputs.Tasks.TryGetValue(t, out var task) ? $"\"{task.Title}\"" : "another task";
        return move.Cause switch
        {
            MoveCause.New => "Planned into free time.",
            MoveCause.HigherPriority when move.CauseRecurringId is { } r && inputs.Recurring.TryGetValue(r, out var rec) => $"Pushed by recurring work \"{rec.Title}\".",
            MoveCause.HigherPriority => $"Pushed by the higher-priority task {Title(move.CauseTaskId)}.",
            MoveCause.DeadlineWork => $"Made room for deadline-bound {Title(move.CauseTaskId)}.",
            MoveCause.CalendarEvent => "A calendar event now covers its slot.",
            // Never say a constant caused it: the log must not reveal when someone set or changed one.
            MoveCause.Constant => "The plan around it changed.",
            MoveCause.EffortChanged => "Its estimate changed.",
            MoveCause.NoRoom => "No room left in the week.",
            _ => "The plan around it changed.",
        };
    }
}
