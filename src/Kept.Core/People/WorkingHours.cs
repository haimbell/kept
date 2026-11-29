using Kept.Core.Organisations;

namespace Kept.Core.People;

/// <summary>
/// A person's own weekly working schedule. Each employee sets theirs; the response clock and the plan run on it.
/// Several periods per day are allowed (a split day).
/// </summary>
public sealed class WorkingHours : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    // Empty, not a default week: EF adds the stored periods to whatever the constructor put here.
    public List<WorkingPeriod> Periods { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
