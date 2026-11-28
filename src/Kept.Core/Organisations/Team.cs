namespace Kept.Core.Organisations;

/// <summary>A group of people with a manager, e.g. Sales. Load targets and known constants can be set per team.</summary>
public sealed class Team : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string Name { get; set; }
    public Guid? ManagerId { get; set; }
    public List<TeamMember> Members { get; set; } = [];
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class TeamMember : IOrgScoped
{
    public Guid OrgId { get; init; }
    public Guid TeamId { get; init; }
    public Guid UserId { get; init; }
}
