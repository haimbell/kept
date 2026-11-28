using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>A task the person accepted with their own estimate and a time. One open per task; history kept.</summary>
public sealed class Commitment : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid WorkItemId { get; init; }
    public Guid CommittedById { get; init; }
    public DateTimeOffset DueAt { get; set; }
    public int EstimateSeconds { get; set; }
    public CommitmentState State { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
}

public enum CommitmentState
{
    Open = 0,
    Kept = 1,
    Missed = 2,
    Renegotiated = 3,
}
