using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Scheduling;

namespace Kept.Core.Tests.Scheduling;

/// <summary>
/// Builds scheduler requests in readable local times ("09:30") on Thursday 3 December 2026, UTC,
/// with stable ids per name so tests can talk about "research" rather than GUIDs.
/// </summary>
internal sealed class PlanBuilder
{
    public static readonly DateOnly Thursday = new(2026, 12, 3);
    private static readonly IScheduler Scheduler = new RuleBasedScheduler();

    private readonly List<Interval> _working = [];
    private readonly List<SchedEvent> _events = [];
    private readonly List<ConstantWindow> _constants = [];
    private readonly List<SchedTask> _tasks = [];
    private readonly List<SchedRecurring> _recurring = [];
    private readonly List<ExistingBlock> _existing = [];
    private readonly Dictionary<Guid, int> _switchCosts = [];
    private readonly List<PlanDay> _days = [];
    private DateTimeOffset _now;
    private DateTimeOffset? _replanUntil;
    private bool _interrupt;
    private ScheduleSettings _settings = new() { ClientPrepMinutes = 0, ClientWrapUpMinutes = 0, DefaultSwitchMinutes = 0 };

    public PlanBuilder(string from = "09:00", string to = "17:00", int days = 1)
    {
        for (var d = 0; d < days; d++)
        {
            var date = Thursday.AddDays(d);
            _days.Add(new PlanDay(date, At(date, "00:00"), At(date.AddDays(1), "00:00")));
            _working.Add(new Interval(At(date, from), At(date, to)));
        }

        _now = At(Thursday, "00:00");
    }

    public static Guid Id(string name) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name)));

    public static DateTimeOffset T(string hhmm, int day = 0) => At(Thursday.AddDays(day), hhmm);

    public static Interval I(string from, string to, int day = 0) => new(T(from, day), T(to, day));

    private static DateTimeOffset At(DateOnly date, string hhmm) =>
        new(date.ToDateTime(TimeOnly.Parse(hhmm)), TimeSpan.Zero);

    public PlanBuilder Settings(Func<ScheduleSettings, ScheduleSettings> change) { _settings = change(_settings); return this; }

    public PlanBuilder Now(string hhmm, int day = 0) { _now = T(hhmm, day); return this; }

    public PlanBuilder Interrupt(string until) { _interrupt = true; _replanUntil = T(until); return this; }

    public PlanBuilder Meeting(string name, string from, string to, MeetingAudience audience = MeetingAudience.Internal, int day = 0)
    {
        _events.Add(new SchedEvent(Id(name), T(from, day), T(to, day), CalendarEventKind.Meeting, audience));
        return this;
    }

    /// <summary>An all-day event that doesn't block: a birthday, a reminder.</summary>
    public PlanBuilder Note(string name, int day = 0)
    {
        _events.Add(new SchedEvent(Id(name), T("00:00", day), T("00:00", day + 1), CalendarEventKind.Note, MeetingAudience.None));
        return this;
    }

    public PlanBuilder Leave(string name, string from, string to, int day = 0)
    {
        _events.Add(new SchedEvent(Id(name), T(from, day), T(to, day), CalendarEventKind.Leave, MeetingAudience.None));
        return this;
    }

    public PlanBuilder Constant(string name, string windowFrom, string windowTo, int minutes, int day = 0)
    {
        _constants.Add(new ConstantWindow(Id(name), T(windowFrom, day), T(windowTo, day), minutes));
        return this;
    }

    public PlanBuilder Task(string name, int minutes, Func<SchedTask, SchedTask>? change = null)
    {
        var task = new SchedTask { Id = Id(name), RemainingMinutes = minutes, CreatedAt = T("00:00").AddMinutes(_tasks.Count) };
        _tasks.Add(change is null ? task : change(task));
        return this;
    }

    public PlanBuilder Recurring(string name, int min, int target, int max, Func<SchedRecurring, SchedRecurring>? change = null)
    {
        var r = new SchedRecurring { Id = Id(name), MinMinutes = min, TargetMinutes = target, MaxMinutes = max, MinBlockMinutes = 15 };
        _recurring.Add(change is null ? r : change(r));
        return this;
    }

    public PlanBuilder Context(string name, int switchMinutes) { _switchCosts[Id(name)] = switchMinutes; return this; }

    public PlanBuilder Block(string task, string from, string to, bool pinned = false, int day = 0, bool recurring = false)
    {
        _existing.Add(new ExistingBlock(Id($"block{_existing.Count}"), recurring ? null : Id(task), recurring ? Id(task) : null, T(from, day), T(to, day), pinned));
        return this;
    }

    /// <summary>Uses a plan's blocks as the existing plan, as if it had been saved.</summary>
    public PlanBuilder Saved(SchedulePlan plan)
    {
        _existing.Clear();
        foreach (var b in plan.Blocks)
        {
            _existing.Add(new ExistingBlock(Id($"block{_existing.Count}"), b.TaskId, b.RecurringId, b.Start, b.End, b.Pinned));
        }

        return this;
    }

    public PlanBuilder Change(string name, Func<SchedTask, SchedTask> change)
    {
        var i = _tasks.FindIndex(t => t.Id == Id(name));
        _tasks[i] = change(_tasks[i]);
        return this;
    }

    public PlanBuilder RemoveTask(string name) { _tasks.RemoveAll(t => t.Id == Id(name)); return this; }

    public ScheduleRequest Request() => new()
    {
        WindowStart = _days[0].Start,
        WindowEnd = _days[^1].End,
        Now = _now,
        ReplanUntil = _replanUntil,
        Interrupt = _interrupt,
        Days = _days,
        WorkingTime = _working,
        Events = _events,
        Constants = _constants,
        Tasks = _tasks,
        Recurring = _recurring,
        Existing = _existing,
        SwitchCosts = _switchCosts,
        Settings = _settings,
    };

    public SchedulePlan Plan() => Scheduler.Plan(Request());

    public FitResult Fit(string name, int minutes, Func<SchedTask, SchedTask>? change = null)
    {
        var task = new SchedTask { Id = Id(name), RemainingMinutes = minutes, CreatedAt = T("00:00").AddMinutes(_tasks.Count) };
        return Scheduler.Fit(Request(), change is null ? task : change(task));
    }
}

internal static class PlanAssertions
{
    /// <summary>"09:00–10:00" style list of a task's blocks.</summary>
    public static string[] Slots(this SchedulePlan plan, string name) =>
        [.. plan.Blocks.Where(b => b.TaskId == PlanBuilder.Id(name) || b.RecurringId == PlanBuilder.Id(name)).Select(b => Format(b.At))];

    public static string Format(Interval i) => $"{i.Start:HH:mm}–{i.End:HH:mm}";

    public static string[] Formats(this IEnumerable<Interval> intervals) => [.. intervals.Select(Format)];
}
