using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// Append-only history of what happened to a task (or recurring work) and why, so slippage is never silent.
/// The log behind every "what moved" message.
/// </summary>
public sealed class PlanEvent : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid? WorkItemId { get; init; }
    public Guid? RecurringWorkId { get; init; }

    /// <summary>Whose plan it happened in, for scheduler events.</summary>
    public Guid? UserId { get; init; }

    /// <summary>Who did it; null when the scheduler did.</summary>
    public Guid? ActorId { get; init; }

    public PlanEventKind Kind { get; init; }

    /// <summary>Names of the fields an update changed.</summary>
    public List<string> Changed { get; init; } = [];

    public string? Reason { get; init; }

    /// <summary>The one-tap reason a person gave (see <see cref="MoveReasons"/>); <see cref="Reason"/> holds their note.</summary>
    public string? ReasonCode { get; init; }

    /// <summary>The task that caused a move ("pushed by the higher-priority task X").</summary>
    public Guid? CauseWorkItemId { get; init; }

    /// <summary>Blocks before and after a move, as JSON: [{"start":..,"end":..}].</summary>
    public string? Before { get; init; }
    public string? After { get; init; }

    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

public enum PlanEventKind
{
    Created = 0,
    Updated = 1,
    Claimed = 2,
    Completed = 3,
    Reopened = 4,
    Dropped = 5,
    Scheduled = 6,
    Moved = 7,
    MovedPastWindow = 8,
    Split = 9,
    Shrunk = 10,
    Unscheduled = 11,
    Missed = 12,
    Escalated = 13,
    Started = 14,
    NotDone = 15,
    Committed = 16,
    Declined = 17,

    /// <summary>A task given to someone came back: they can't do it by then, and said why (their manager sees it).</summary>
    CantByThen = 18,

    /// <summary>Their manager changed a task's horizon or rank; the person is told (Needs you push).</summary>
    Reprioritised = 19,

    /// <summary>Set waiting on someone (the morning cleanup, or a ticket that is someone else's move in Twenty).</summary>
    Waiting = 20,

    /// <summary>Put back by Undo: where it was before the change that moved it.</summary>
    Undone = 21,
}
