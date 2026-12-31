using Kept.Core.Calendar;
using Kept.Core.Planning;

namespace Kept.Core.Scheduling;

/// <summary>
/// Everything the scheduler needs for one person and one planning window, already expanded into concrete
/// instants (see <see cref="PlanningCalendar"/>). The scheduler is a pure function of this.
/// </summary>
public sealed record ScheduleRequest
{
    public required DateTimeOffset WindowStart { get; init; }
    public required DateTimeOffset WindowEnd { get; init; }

    /// <summary>Nothing is placed before now; blocks that started before now are kept as they are.</summary>
    public required DateTimeOffset Now { get; init; }

    /// <summary>Only re-plan up to here (an interrupt replans the rest of today). Defaults to the window end.</summary>
    public DateTimeOffset? ReplanUntil { get; init; }

    /// <summary>An interrupt: only deadline-bound work is placed anew; flexible work moves only when displaced.</summary>
    public bool Interrupt { get; init; }

    /// <summary>
    /// "Replan week": unpinned work is placed afresh instead of kept where it was (stability off). Pinned blocks and
    /// work under way still stay; moves are still reported against the previous plan.
    /// </summary>
    public bool Reflow { get; init; }

    /// <summary>The person's days in the window, with their local midnight boundaries.</summary>
    public IReadOnlyList<PlanDay> Days { get; init; } = [];

    /// <summary>Working time as concrete intervals.</summary>
    public IReadOnlyList<Interval> WorkingTime { get; init; } = [];

    public IReadOnlyList<SchedEvent> Events { get; init; } = [];
    public IReadOnlyList<ConstantWindow> Constants { get; init; } = [];
    public IReadOnlyList<SchedTask> Tasks { get; init; } = [];
    public IReadOnlyList<SchedRecurring> Recurring { get; init; } = [];

    /// <summary>The current plan (pinned and unpinned blocks), the reference for stability and for "what moved".</summary>
    public IReadOnlyList<ExistingBlock> Existing { get; init; } = [];

    /// <summary>Switch cost in minutes per context, after the person's own overrides.</summary>
    public IReadOnlyDictionary<Guid, int> SwitchCosts { get; init; } = new Dictionary<Guid, int>();

    public ScheduleSettings Settings { get; init; } = new();
}

public sealed record PlanDay(DateOnly Date, DateTimeOffset Start, DateTimeOffset End)
{
    public Interval Bounds => new(Start, End);
}

public sealed record ScheduleSettings
{
    /// <summary>Free time is cut into slots of at least this.</summary>
    public int MinSlotMinutes { get; init; } = 15;

    /// <summary>Work under way runs to its end, or to this many minutes from now if sooner: the next natural break.</summary>
    public int NaturalBreakMinutes { get; init; } = 15;
    public int DefaultSwitchMinutes { get; init; } = 10;
    public int ClientPrepMinutes { get; init; } = 15;
    public int ClientWrapUpMinutes { get; init; } = 10;
    public int InternalPrepMinutes { get; init; }
    public int InternalWrapUpMinutes { get; init; }

    /// <summary>
    /// Step 8 says budgets grow toward their maximum while time remains, step 9 that free time stays free.
    /// Kept favours free time: budgets grow to target, and to maximum only when this is on.
    /// </summary>
    public bool GrowRecurringToMax { get; init; }
}

public sealed record SchedEvent(Guid Id, DateTimeOffset Start, DateTimeOffset End, CalendarEventKind Kind, MeetingAudience Audience)
{
    public Interval At => new(Start, End);
}

/// <summary>Room to keep for a constant on one day: <see cref="DurationMinutes"/> somewhere inside the window.</summary>
public sealed record ConstantWindow(Guid ConstantId, DateTimeOffset WindowStart, DateTimeOffset WindowEnd, int DurationMinutes);

public sealed record SchedTask
{
    public required Guid Id { get; init; }
    public TimeClass TimeClass { get; init; }

    /// <summary>Effort still to plan as of now: the estimate minus what was already done before now.</summary>
    public required int RemainingMinutes { get; init; }
    public int MinBlockMinutes { get; init; } = 15;
    public bool Splittable { get; init; }
    public Guid? ContextId { get; init; }
    public Horizon Horizon { get; init; } = Horizon.ThisWeek;
    public int Rank { get; init; } = 50;
    public DateTimeOffset? TargetAt { get; init; }
    public DateTimeOffset? DeadlineAt { get; init; }
    public DateTimeOffset? NotBefore { get; init; }
    public IReadOnlyList<Guid> DependsOn { get; init; } = [];

    /// <summary>
    /// Only place it, whole, before this: past it, whoever gave it chooses what happens (<see cref="TimeFrame"/>), so it
    /// stays unplaced instead of landing late.
    /// </summary>
    public DateTimeOffset? Within { get; init; }

    /// <summary>When the person committed to it (older commitments go first among equals).</summary>
    public DateTimeOffset? CommittedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Its clock is running: what is left of it is placed first, from now.</summary>
    public bool Running { get; init; }

    internal bool IsDeadlineBound => TimeClass == TimeClass.DeadlineBound && (TargetAt ?? DeadlineAt) is not null;
}

/// <summary>Recurring work with the budget still open in the window, in minutes.</summary>
public sealed record SchedRecurring
{
    public required Guid Id { get; init; }
    public int MinMinutes { get; init; }
    public int TargetMinutes { get; init; }
    public int MaxMinutes { get; init; }
    public Guid? ContextId { get; init; }
    public Horizon Horizon { get; init; } = Horizon.ThisWeek;
    public int Rank { get; init; } = 50;
    public int MinBlockMinutes { get; init; } = 30;
}

public sealed record ExistingBlock(Guid Id, Guid? TaskId, Guid? RecurringId, DateTimeOffset Start, DateTimeOffset End, bool Pinned)
{
    public Interval At => new(Start, End);
}
