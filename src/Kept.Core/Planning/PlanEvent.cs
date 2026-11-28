namespace Kept.Core.Planning;

/// <summary>
/// Append-only history of what happened to a work item and who did it, so slippage is never silent.
/// </summary>
public sealed class PlanEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid WorkItemId { get; init; }
    public Guid? ActorId { get; init; }
    public PlanEventKind Kind { get; init; }

    /// <summary>Names of the fields an update changed.</summary>
    public List<string> Changed { get; init; } = [];

    public string? Reason { get; init; }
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
}
