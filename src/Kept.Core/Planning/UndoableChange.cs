using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// One change someone made to a person's plan (a task added, moved or resized), with the plan around it before and after,
/// so it can be undone with everything it pushed aside. The history (<see cref="PlanEvent"/>) can't tell that on its own:
/// a block pushed by a pushed block, or by recurring work, names no task that caused it, and a change over two weeks is
/// planned in two goes. Holds ids and times only, never titles, and is kept for <see cref="UndoableFor"/>.
/// </summary>
public sealed class UndoableChange : IOrgScoped
{
    /// <summary>How long a change can be undone.</summary>
    public static readonly TimeSpan UndoableFor = TimeSpan.FromHours(24);

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>Whose plan it changed.</summary>
    public Guid UserId { get; init; }

    /// <summary>Who made the change: the person, or a manager.</summary>
    public Guid ActorId { get; init; }

    /// <summary>The task it was about; null when it was recurring work.</summary>
    public Guid? WorkItemId { get; init; }
    public Guid? RecurringWorkId { get; init; }

    /// <summary>The task was added (undo drops it); otherwise it was moved or resized.</summary>
    public bool Added { get; init; }

    /// <summary>How many other tasks and recurring blocks it moved.</summary>
    public int Moved { get; init; }

    /// <summary>A <see cref="PlanChangeState"/>, as JSON.</summary>
    public required string State { get; init; }

    public DateTimeOffset At { get; init; }
    public DateTimeOffset? UndoneAt { get; set; }
}

/// <summary>The planned blocks of the weeks a change touched, and its task's own fields, before and after it.</summary>
public sealed record PlanChangeState(
    IReadOnlyList<DateOnly> Weeks,
    IReadOnlyList<PlanChangeBlock> Before,
    IReadOnlyList<PlanChangeBlock> After,
    PlanChangeTask? TaskBefore,
    PlanChangeTask? TaskAfter,
    IReadOnlyDictionary<Guid, DateTimeOffset?> NotBefore);

public sealed record PlanChangeBlock(Guid? TaskId, Guid? RecurringId, DateTimeOffset Start, DateTimeOffset End, bool Pinned);

/// <summary>What a move or a resize changes on the task itself.</summary>
public sealed record PlanChangeTask(DateTimeOffset? NotBefore, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, int? EffortSeconds, Guid? CommitmentId, int? CommitmentSeconds);
