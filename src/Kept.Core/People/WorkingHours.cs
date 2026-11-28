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
    public List<WorkingPeriod> Periods { get; set; } = WorkingPeriod.DefaultWeek();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
