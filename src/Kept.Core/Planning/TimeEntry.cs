using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>The actual: time spent on a task or recurring work.</summary>
public sealed class TimeEntry : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public Guid? WorkItemId { get; init; }
    public Guid? RecurringWorkId { get; init; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset? End { get; set; }
    public TimeEntrySource Source { get; init; }
}

public enum TimeEntrySource
{
    Prompt = 0,
    Timer = 1,
    Signal = 2,
    Manual = 3,
}
