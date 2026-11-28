using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>A planned stretch of time for a task or recurring work. The plan; rebuilt by the scheduler except pinned blocks.</summary>
public sealed class ScheduledBlock : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public Guid? WorkItemId { get; init; }
    public Guid? RecurringWorkId { get; init; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }

    /// <summary>Placed by the person by hand; the scheduler never moves it.</summary>
    public bool Pinned { get; set; }

    /// <summary>1-based part number when a task is split ("part 1 of 2").</summary>
    public int Part { get; set; } = 1;
    public int PartCount { get; set; } = 1;
    public DateTimeOffset PlannedAt { get; set; } = DateTimeOffset.UtcNow;
}
