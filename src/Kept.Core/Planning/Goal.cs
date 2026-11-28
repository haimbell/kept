using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>An outcome ("close the Q1 audit"). Has tasks; can sit under a parent goal.</summary>
public sealed class Goal : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string Title { get; set; }
    public string? Notes { get; set; }
    public Guid OwnerId { get; set; }
    public Guid? AssigneeId { get; set; }
    public Guid? ParentGoalId { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public Horizon Horizon { get; set; } = Horizon.ThisWeek;
    public int Rank { get; set; } = WorkItem.DefaultRank;
    public WorkStatus Status { get; set; }
    public List<string> Tags { get; set; } = [];
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
