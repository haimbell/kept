using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// Someone set an item aside on their Needs attention list: "Not me" on an unassigned mission, or "Seen" on a
/// teammate's move past the window. Only hides it for that person; the work itself is unchanged.
/// </summary>
public sealed class AttentionDismissal : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public Guid? WorkItemId { get; init; }
    public Guid? PlanEventId { get; init; }
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}
