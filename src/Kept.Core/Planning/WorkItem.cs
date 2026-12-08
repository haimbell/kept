using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// A task: one step a person does, or nobody yet (an unassigned mission anyone in the org can claim).
/// Kept plans the time for it; the tracker or inbox it came from stays the source of truth.
/// </summary>
public sealed class WorkItem : IOrgScoped
{
    public const int MinRank = 0;
    public const int MaxRank = 100;
    public const int DefaultRank = 50;
    public const int MaxEffortSeconds = 7 * 24 * 3600;
    public const int DefaultMinBlockMinutes = 15;
    public const int DefaultEffortSeconds = 30 * 60;

    /// <summary>What anyone but the owner sees of a <see cref="Private"/> task, wherever a title would show.</summary>
    public const string PrivateTitle = "Personal · busy";

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>Who does it. Null is an unassigned mission.</summary>
    public Guid? OwnerId { get; set; }

    /// <summary>Who asked for it; when that is someone else, the task shows "From Dana".</summary>
    public Guid CreatedById { get; init; }

    public required string Title { get; set; }
    public string? Notes { get; set; }

    public TimeClass TimeClass { get; set; }
    public Horizon Horizon { get; set; } = Horizon.ThisWeek;

    /// <summary>0–100, ordering work within a horizon. Rises near the deadline unless the owner pins it.</summary>
    public int Rank { get; set; } = DefaultRank;
    public bool RankPinned { get; set; }

    /// <summary>The assignee's own estimate, from seconds (a one-line reply) to days. Wins over the others.</summary>
    public int? EffortSeconds { get; set; }

    /// <summary>The estimate of whoever assigned it.</summary>
    public int? ManagerEffortSeconds { get; set; }

    /// <summary>The AI's or a policy template's guess, used only when nobody estimated.</summary>
    public int? HintEffortSeconds { get; set; }

    /// <summary>The shortest slot where it can really be done; a task never lands in a shorter one.</summary>
    public int MinBlockMinutes { get; set; } = DefaultMinBlockMinutes;

    /// <summary>May span several blocks, each at least <see cref="MinBlockMinutes"/>.</summary>
    public bool Splittable { get; set; }

    public Guid? ContextId { get; set; }

    /// <summary>When it should be done by (policy target, commitment time).</summary>
    public DateTimeOffset? TargetAt { get; set; }

    /// <summary>The hard limit; past it the task is missed.</summary>
    public DateTimeOffset? DeadlineAt { get; set; }

    /// <summary>Not before this time (a wait: "chase 3 days after reach-out").</summary>
    public DateTimeOffset? NotBefore { get; set; }

    /// <summary>
    /// While <see cref="WorkStatus.Waiting"/>: when to check back, and the task opens again (the planner reopens it).
    /// Null: it waits on its source instead (a Twenty ticket, until it is on us again).
    /// </summary>
    public DateTimeOffset? WaitingUntil { get; set; }

    /// <summary>Open tasks that must be done first.</summary>
    public List<Guid> DependsOn { get; set; } = [];

    public Guid? GoalId { get; set; }
    public Guid? TriggerEventId { get; set; }
    public Guid? ExternalItemId { get; set; }
    public Guid? RecurringWorkId { get; set; }

    /// <summary>The routine this task is one cycle of; <see cref="RoutineDue"/> is that cycle's due day. One task per cycle.</summary>
    public Guid? RoutineId { get; set; }
    public DateOnly? RoutineDue { get; set; }

    public WorkStatus Status { get; set; }
    public List<string> Tags { get; set; } = [];

    /// <summary>A plain link back to where it came from, when there is no linked external item.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>
    /// Came from an account its owner marked Private (a personal Gmail or Calendar): only the owner ever sees its title
    /// or details. Anyone else sees it, at most, as <see cref="PrivateTitle"/>; it is never searchable by them, and its
    /// response policy tells nobody but the owner.
    /// </summary>
    public bool Private { get; set; }

    /// <summary>
    /// A source handed it to the owner (a meeting's action item): it waits for their Accept like a task someone gave
    /// them, though nobody in Kept did. Accept, Pick a time or Not relevant answers it.
    /// </summary>
    public bool AwaitsAccept { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>The estimate the plan uses: the assignee's, else the manager's, else the hint, else 30 minutes.</summary>
    /// <summary>The title as <paramref name="viewerId"/> may see it: <see cref="PrivateTitle"/> for someone else's private task.</summary>
    public string TitleFor(Guid? viewerId) => Private && OwnerId != viewerId ? PrivateTitle : Title;

    public int EffectiveEffortSeconds => EffortSeconds ?? ManagerEffortSeconds ?? HintEffortSeconds ?? DefaultEffortSeconds;
}
