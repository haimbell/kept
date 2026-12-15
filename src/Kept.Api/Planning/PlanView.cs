using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

public sealed record SpanDto(DateTimeOffset Start, DateTimeOffset End);

public sealed record EventDto(
    Guid Id, string Title, DateTimeOffset Start, DateTimeOffset End, bool AllDay,
    CalendarEventKind Kind, bool Fixed, MeetingAudience Audience, Lateness Lateness, string? Url, bool? BlocksOverride = null);

/// <summary>Where a task came from, as a chip: "jira FIN-230", "email", "person Dana Levi", "recurring", "link".</summary>
/// <param name="Account">The person's own label of the account it came through ("Work", "Personal"), when they have several.</param>
public sealed record SourceDto(string Kind, string? Label, string? Url, string? Account = null);

/// <param name="Waiting">Someone gave it to the person and it waits for their reply: its time is held tentatively (drawn dashed, "waiting for you").</param>
/// <param name="Done">A past block of the person's work that is done (a ticket that left "on us" in Twenty is done at the time it left).</param>
public sealed record BlockTaskDto(
    Guid Id, string Title, TimeClass TimeClass, Horizon Horizon, int Rank, IReadOnlyList<string> Tags,
    IReadOnlyList<SourceDto> Sources, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt,
    string? Context, int EffortSeconds, Guid? GoalId, bool Waiting = false, bool Done = false);

public sealed record BlockRecurringDto(Guid Id, string Title, int MinMinutes, int TargetMinutes, int MaxMinutes, int PlannedMinutes, IReadOnlyList<string> Tags);

/// <summary>blockType: deadline, focus or recurring (the design's chip and colour). Overlaps: what a pinned block sits on.</summary>
/// <param name="State">
/// How far along its task is, on a manager's view of someone's plan only (PersonPlanModule): done, started (open, with a
/// block that began before now or time tracked) or notStarted. Null on the person's own plan and for recurring work.
/// </param>
public sealed record BlockDto(
    Guid? Id, DateTimeOffset Start, DateTimeOffset End, string BlockType, bool Pinned, int Part, int PartCount,
    BlockTaskDto? Task, BlockRecurringDto? Recurring, IReadOnlyList<OverlapDto>? Overlaps = null, string? State = null);

public sealed record ShoulderDto(ShoulderKind Kind, DateTimeOffset Start, DateTimeOffset End, int Minutes, string? Context);

/// <summary>Room kept for a constant. Only the owner ever gets the name. Moved: the owner moved it on this day only.</summary>
public sealed record ConstantRoomDto(Guid Id, string? Name, DateTimeOffset Start, DateTimeOffset End, int Minutes, bool FullRoom, bool SetByManager, bool Moved = false);

public sealed record SummaryDto(
    int WorkingMinutes, int AvailableMinutes, int MeetingMinutes, int TaskMinutes, int PlannedMinutes,
    int ShoulderMinutes, int SwitchCount, int SwitchMinutes, int PrepMinutes, int WrapUpMinutes,
    int ActualMinutes, int FreeMinutes, int ConstantMinutes);

/// <summary>kind: block, meeting, constant or free.</summary>
public sealed record NowDto(string Kind, Guid? Id, string? Title, DateTimeOffset Start, DateTimeOffset End);

public sealed record NotFittedDto(Guid? TaskId, Guid? RecurringId, string Title, int MissingMinutes, NotFittedReason Reason);

public sealed record AtRiskDto(Guid TaskId, string Title, RiskKind Kind, DateTimeOffset? PlannedEnd, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt);

public sealed record MoveDto(
    Guid? TaskId, Guid? RecurringId, string Title, MoveKind Kind, MoveCause Cause, Guid? CauseTaskId, string? CauseTitle,
    IReadOnlyList<SpanDto> Before, IReadOnlyList<SpanDto> After);

public sealed record ReportDto(
    IReadOnlyList<NotFittedDto> NotFitted, IReadOnlyList<AtRiskDto> AtRisk, int SwitchCount, IReadOnlyList<MoveDto> Moves,
    IReadOnlyList<Guid> RecurringBelowMinimum);

/// <summary>
/// What "Replan week" did, counted over the week: tasks moved, newly placed and not fitting this week, with what it
/// had to work with (open tasks, recurring work, pinned blocks it left alone), so the UI can say why nothing changed.
/// </summary>
public sealed record ReplanSummaryDto(int OpenTasks, int Recurring, int Moved, int Placed, int DidNotFit, int Pinned);

public sealed record DayDto(
    DateOnly Date, string TimeZone, DateTimeOffset DayStart, DateTimeOffset DayEnd,
    IReadOnlyList<SpanDto> WorkingHours, IReadOnlyList<EventDto> Events, IReadOnlyList<BlockDto> Blocks,
    IReadOnlyList<ShoulderDto> Shoulders, IReadOnlyList<ConstantRoomDto> Constants, IReadOnlyList<SpanDto> Free,
    SummaryDto Summary, NowDto? Now, ReportDto? Report, ReplanSummaryDto? Replan = null);

public sealed record WeekDto(DateOnly Start, string TimeZone, IReadOnlyList<DayDto> Days, ReportDto Report);

/// <summary>Turns a plan into the day and week views. The person sees their own detail, constant names included.</summary>
public sealed class PlanViewBuilder(KeptDbContext db, TimeProvider clock)
{
    private TaskSources _sources = new();

    /// <summary>The person's done work that still has (past) blocks in the plan: shown with its title, as done.</summary>
    private Dictionary<Guid, WorkItem> _done = [];

    public async Task<WeekDto> WeekAsync(PlanOutcome outcome, CancellationToken ct = default)
    {
        await LoadLinksAsync(outcome, ct);
        var report = Report(outcome);
        return new WeekDto(outcome.Inputs.WeekStart, outcome.Inputs.User.TimeZone,
            [.. outcome.Inputs.Days.Select(d => Day(outcome, d, null))], report);
    }

    public async Task<DayDto> DayAsync(PlanOutcome outcome, DateOnly date, CancellationToken ct = default)
    {
        await LoadLinksAsync(outcome, ct);
        var day =outcome.Inputs.Days.Single(d => d.Date == date);
        return Day(outcome, day, Report(outcome));
    }

    private async Task LoadLinksAsync(PlanOutcome outcome, CancellationToken ct)
    {
        var inputs = outcome.Inputs;
        var gone = outcome.Plan.Blocks.Where(b => b.TaskId is { } t && !inputs.Tasks.ContainsKey(t)).Select(b => b.TaskId!.Value).Distinct().ToList();
        _done = gone.Count == 0 ? [] : await db.WorkItems.AsNoTracking()
            .Where(w => gone.Contains(w.Id) && w.OwnerId == inputs.User.Id && w.Status == WorkStatus.Done).ToDictionaryAsync(w => w.Id, ct);
        _sources = await TaskSources.LoadAsync(db, [.. inputs.Tasks.Values, .. _done.Values], inputs.User.Id, inputs.User.OrgId, ct);
    }

    private DayDto Day(PlanOutcome outcome, PlanDay day, ReportDto? report)
    {
        var (inputs, plan) = (outcome.Inputs, outcome.Plan);
        var bounds = day.Bounds;
        bool InDay(DateTimeOffset start, DateTimeOffset end) => start < bounds.End && end > bounds.Start;

        var summary = plan.Days.SingleOrDefault(d => d.Date == day.Date) ?? new DaySummary { Date = day.Date };
        var blocks = plan.Blocks.Where(b => InDay(b.Start, b.End)).Select(b => Block(b, inputs, plan)).ToList();
        var events = inputs.Events.Where(e => InDay(e.Start, e.End))
            .Select(e => new EventDto(e.Id, e.Title, e.Start, e.End, e.AllDay, e.Kind, e.Fixed, e.Audience, e.Lateness, e.Url, e.Blocks)).ToList();
        var constants = plan.Constants.Where(c => InDay(c.Start, c.End)).Select(c =>
        {
            var constant = inputs.Constants.GetValueOrDefault(c.ConstantId);
            return new ConstantRoomDto(c.ConstantId, constant?.Name, c.Start, c.End, c.Minutes, c.FullRoom, constant?.TeamId is not null,
                constant?.OverrideOn(day.Date) is not null);
        }).ToList();
        var shoulders = plan.Shoulders.Where(s => bounds.Contains(s.Start) || bounds.Contains(s.End))
            .Select(s => new ShoulderDto(s.Kind, s.Start, s.End, s.Minutes, ContextName(s.ContextId, inputs))).ToList();

        return new DayDto(
            day.Date, inputs.User.TimeZone, day.Start, day.End,
            [.. inputs.Working.Where(w => InDay(w.Start, w.End)).Select(w => new SpanDto(w.Start, w.End))],
            events, blocks, shoulders, constants,
            [.. plan.Free.Where(f => InDay(f.Start, f.End)).Select(f => new SpanDto(f.Start, f.End))],
            new SummaryDto(summary.WorkingMinutes, summary.AvailableMinutes, summary.MeetingMinutes, summary.TaskMinutes, summary.PlannedMinutes,
                summary.ShoulderMinutes, summary.SwitchCount, summary.SwitchMinutes, summary.PrepMinutes, summary.WrapUpMinutes,
                summary.ActualMinutes, summary.FreeMinutes, summary.ConstantMinutes),
            Now(blocks, events, constants, plan, bounds),
            report);
    }

    private NowDto? Now(List<BlockDto> blocks, List<EventDto> events, List<ConstantRoomDto> constants, SchedulePlan plan, Interval bounds)
    {
        var now = clock.GetUtcNow();
        if (!bounds.Contains(now))
        {
            return null;
        }

        if (events.FirstOrDefault(e => e.Kind == CalendarEventKind.Meeting && e.Start <= now && now < e.End) is { } meeting)
        {
            return new NowDto("meeting", meeting.Id, meeting.Title, meeting.Start, meeting.End);
        }

        if (blocks.FirstOrDefault(b => b.Start <= now && now < b.End) is { } block)
        {
            return new NowDto("block", block.Id, block.Task?.Title ?? block.Recurring?.Title, block.Start, block.End);
        }

        if (constants.FirstOrDefault(c => c.Start <= now && now < c.End) is { } constant)
        {
            return new NowDto("constant", constant.Id, constant.Name, constant.Start, constant.End);
        }

        return plan.Free.FirstOrDefault(f => f.Contains(now)) is { IsEmpty: false } free
            ? new NowDto("free", null, null, free.Start, free.End)
            : null;
    }

    private BlockDto Block(PlannedBlock b, PlanInputs inputs, SchedulePlan plan) =>
        b.Pinned && b.End > inputs.Request.Now
            ? Plain(b, inputs, plan) with { Overlaps = Overlaps.Find(b.Start, b.End, inputs, Overlaps.Of(plan), b.ExistingId) }
            : Plain(b, inputs, plan) with { Overlaps = [] };

    private BlockDto Plain(PlannedBlock b, PlanInputs inputs, SchedulePlan plan)
    {
        if (b.TaskId is { } taskId && inputs.Tasks.TryGetValue(taskId, out var t))
        {
            var deadlineBound = inputs.Request.Tasks.FirstOrDefault(x => x.Id == taskId)?.TimeClass == TimeClass.DeadlineBound;
            return new BlockDto(b.ExistingId, b.Start, b.End, deadlineBound ? "deadline" : "focus", b.Pinned, b.Part, b.PartCount,
                new BlockTaskDto(t.Id, t.Title, deadlineBound ? TimeClass.DeadlineBound : t.TimeClass, t.Horizon, t.Rank, t.Tags,
                    Sources(t), t.TargetAt ?? inputs.Request.Tasks.First(x => x.Id == taskId).TargetAt, t.DeadlineAt,
                    ContextName(t.ContextId, inputs), t.EffectiveEffortSeconds, t.GoalId, inputs.Tentative.Contains(taskId)),
                null);
        }

        if (b.RecurringId is { } recurringId && inputs.Recurring.TryGetValue(recurringId, out var r))
        {
            var planned = plan.Blocks.Where(x => x.RecurringId == recurringId).Sum(x => x.Minutes);
            return new BlockDto(b.ExistingId, b.Start, b.End, "recurring", b.Pinned, b.Part, b.PartCount, null,
                new BlockRecurringDto(r.Id, r.Title, r.MinMinutes, r.TargetMinutes, r.MaxMinutes, planned, r.Tags));
        }

        // Past blocks of the person's done work: its title and type, marked done.
        if (b.TaskId is { } doneId && _done.TryGetValue(doneId, out var d))
        {
            return new BlockDto(b.ExistingId, b.Start, b.End, d.TimeClass == TimeClass.DeadlineBound ? "deadline" : "focus", b.Pinned, b.Part, b.PartCount,
                new BlockTaskDto(d.Id, d.Title, d.TimeClass, d.Horizon, d.Rank, d.Tags, Sources(d), d.TargetAt, d.DeadlineAt,
                    ContextName(d.ContextId, inputs), d.EffectiveEffortSeconds, d.GoalId, Done: true),
                null);
        }

        // Past blocks of work that is gone (dropped, someone else's): still shown, without detail.
        return new BlockDto(b.ExistingId, b.Start, b.End, "focus", b.Pinned, b.Part, b.PartCount, null, null);
    }

    private List<SourceDto> Sources(WorkItem t) => _sources.For(t);

    /// <summary>The replan's counts, of tasks (recurring budgets reflow too but aren't counted). A task that moved and also lost room counts once, as not fitting.</summary>
    public static ReplanSummaryDto Summary(PlanOutcome outcome)
    {
        var (inputs, plan) = (outcome.Inputs, outcome.Plan);
        var didNotFit = plan.Report.NotFitted.Where(n => n.TaskId is not null).Select(n => n.TaskId!.Value).ToHashSet();
        var moves = plan.Report.Moves.Where(m => m.TaskId is { } t && !didNotFit.Contains(t)).ToList();
        var now = inputs.Request.Now;
        return new ReplanSummaryDto(
            inputs.Tasks.Count,
            inputs.Recurring.Count,
            moves.Count(m => m.Kind is MoveKind.Moved or MoveKind.Split or MoveKind.Shrunk),
            moves.Count(m => m.Kind == MoveKind.Added),
            didNotFit.Count,
            plan.Blocks.Count(b => b.Pinned && b.End > now));
    }

    private static string? ContextName(Guid? id, PlanInputs inputs) => id is { } c && inputs.Contexts.TryGetValue(c, out var ctx) ? ctx.Name : null;

    private static ReportDto Report(PlanOutcome outcome)
    {
        var (inputs, plan) = (outcome.Inputs, outcome.Plan);
        string Title(Guid? taskId, Guid? recurringId) =>
            taskId is { } t && inputs.Tasks.TryGetValue(t, out var task) ? task.Title
            : recurringId is { } r && inputs.Recurring.TryGetValue(r, out var rec) ? rec.Title
            : "";
        static List<SpanDto> Spans(IEnumerable<Interval> i) => [.. i.Select(x => new SpanDto(x.Start, x.End))];
        return new ReportDto(
            [.. plan.Report.NotFitted.Select(n => new NotFittedDto(n.TaskId, n.RecurringId, Title(n.TaskId, n.RecurringId), n.MissingMinutes, n.Reason))],
            [.. plan.Report.AtRisk.Select(a => new AtRiskDto(a.TaskId, Title(a.TaskId, null), a.Kind, a.PlannedEnd, a.TargetAt, a.DeadlineAt))],
            plan.Report.SwitchCount,
            [.. plan.Report.Moves.Select(m => new MoveDto(m.TaskId, m.RecurringId, Title(m.TaskId, m.RecurringId), m.Kind, m.Cause,
                m.CauseTaskId, m.CauseTaskId is null ? null : Title(m.CauseTaskId, null), Spans(m.Before), Spans(m.After)))],
            [.. plan.Report.RecurringShort.Select(r => r.RecurringId)]);
    }
}
