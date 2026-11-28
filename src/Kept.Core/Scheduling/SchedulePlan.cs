namespace Kept.Core.Scheduling;

/// <summary>The plan for the window plus the report: what did not fit, what is at risk, what moved and why.</summary>
public sealed record SchedulePlan
{
    /// <summary>Every block in the window, kept ones included, by start.</summary>
    public IReadOnlyList<PlannedBlock> Blocks { get; init; } = [];

    /// <summary>The time around blocks the plan already counts: switches, prep, wrap-up.</summary>
    public IReadOnlyList<Shoulder> Shoulders { get; init; } = [];

    /// <summary>Where room was kept for constants (shown to the owner only).</summary>
    public IReadOnlyList<ReservedConstant> Constants { get; init; } = [];

    /// <summary>Free working time left free, in slots of at least the minimum slot.</summary>
    public IReadOnlyList<Interval> Free { get; init; } = [];

    public IReadOnlyList<DaySummary> Days { get; init; } = [];
    public ScheduleReport Report { get; init; } = new();
}

public sealed record PlannedBlock
{
    public Guid? TaskId { get; init; }
    public Guid? RecurringId { get; init; }
    public required DateTimeOffset Start { get; init; }
    public required DateTimeOffset End { get; init; }
    public bool Pinned { get; init; }

    /// <summary>Kept as it was: it started before now, is outside the replan range, or is pinned.</summary>
    public bool Kept { get; init; }

    public int Part { get; init; } = 1;
    public int PartCount { get; init; } = 1;
    public Guid? ContextId { get; init; }

    /// <summary>The persisted block this is, when it did not change.</summary>
    public Guid? ExistingId { get; init; }

    public Interval At => new(Start, End);
    public int Minutes => At.Minutes;
}

public enum ShoulderKind
{
    Switch = 0,
    Prep = 1,
    WrapUp = 2,
}

public sealed record Shoulder(ShoulderKind Kind, DateTimeOffset Start, DateTimeOffset End, int Minutes, Guid? ContextId, Guid? EventId)
{
    public Interval At => new(Start, End);
}

public sealed record ReservedConstant(Guid ConstantId, DateTimeOffset Start, DateTimeOffset End, bool FullRoom)
{
    public int Minutes => new Interval(Start, End).Minutes;
}

public sealed record DaySummary
{
    public required DateOnly Date { get; init; }
    public int WorkingMinutes { get; init; }

    /// <summary>Working time minus constants: the denominator of load.</summary>
    public int AvailableMinutes { get; init; }
    public int MeetingMinutes { get; init; }
    public int TaskMinutes { get; init; }

    /// <summary>What the day looks like: meetings plus planned work.</summary>
    public int PlannedMinutes => MeetingMinutes + TaskMinutes;
    public int SwitchCount { get; init; }
    public int SwitchMinutes { get; init; }
    public int PrepMinutes { get; init; }
    public int WrapUpMinutes { get; init; }
    public int ShoulderMinutes => SwitchMinutes + PrepMinutes + WrapUpMinutes;

    /// <summary>What it really takes: planned plus shoulders.</summary>
    public int ActualMinutes => PlannedMinutes + ShoulderMinutes;
    public int FreeMinutes { get; init; }
    public int ConstantMinutes { get; init; }
}

public sealed record ScheduleReport
{
    public IReadOnlyList<NotFitted> NotFitted { get; init; } = [];
    public IReadOnlyList<AtRisk> AtRisk { get; init; } = [];
    public int SwitchCount { get; init; }
    public IReadOnlyList<PlanMove> Moves { get; init; } = [];

    /// <summary>Recurring budgets pushed below their minimum: never silently.</summary>
    public IReadOnlyList<RecurringShort> RecurringShort { get; init; } = [];

    /// <summary>Constants that could not get their full room.</summary>
    public IReadOnlyList<Guid> ConstantsSqueezed { get; init; } = [];
}

public enum NotFittedReason
{
    NoRoom = 0,
    WaitingOnDependency = 1,
    RoomKeptForRecurring = 2,
}

public sealed record NotFitted(Guid? TaskId, Guid? RecurringId, int MissingMinutes, NotFittedReason Reason);

public enum RiskKind
{
    /// <summary>Placed, but after its target (still before the deadline).</summary>
    PastTarget = 0,

    /// <summary>Placed after its deadline.</summary>
    PastDeadline = 1,

    /// <summary>No room at all in the window.</summary>
    NotPlaced = 2,
}

public sealed record AtRisk(Guid TaskId, RiskKind Kind, DateTimeOffset? PlannedEnd, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt);

public enum MoveKind
{
    Added = 0,
    Moved = 1,
    Split = 2,
    Shrunk = 3,
    Unscheduled = 4,
}

public enum MoveCause
{
    /// <summary>A higher-priority task took the slot.</summary>
    HigherPriority = 0,

    /// <summary>New deadline-bound work took the slot.</summary>
    DeadlineWork = 1,

    /// <summary>A calendar event now covers the slot.</summary>
    CalendarEvent = 2,

    /// <summary>The slot is now room kept for a constant.</summary>
    Constant = 3,

    /// <summary>The effort or budget changed.</summary>
    EffortChanged = 4,

    /// <summary>There is no longer room in the window.</summary>
    NoRoom = 5,

    /// <summary>Newly planned.</summary>
    New = 6,

    /// <summary>The slot became shorter or otherwise unusable (e.g. a switch cost now in front of it).</summary>
    Reshuffled = 7,
}

public sealed record PlanMove
{
    public Guid? TaskId { get; init; }
    public Guid? RecurringId { get; init; }
    public required MoveKind Kind { get; init; }
    public required MoveCause Cause { get; init; }
    public IReadOnlyList<Interval> Before { get; init; } = [];
    public IReadOnlyList<Interval> After { get; init; } = [];
    public Guid? CauseTaskId { get; init; }
    public Guid? CauseRecurringId { get; init; }
    public Guid? CauseEventId { get; init; }
}

/// <summary>The dry-run answer: does it fit, where, and what would move.</summary>
public sealed record FitResult
{
    public required bool Fits { get; init; }
    public IReadOnlyList<Interval> Placement { get; init; } = [];
    public int MissingMinutes { get; init; }
    public AtRisk? Risk { get; init; }
    public IReadOnlyList<PlanMove> Moves { get; init; } = [];
}

public sealed record RecurringShort(Guid RecurringId, int PlacedMinutes, int MinMinutes);
