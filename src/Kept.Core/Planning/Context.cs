using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>Where work happens (email, IDE, CRM, calls). Switching between contexts costs time the plan reserves.</summary>
public sealed class Context : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string Name { get; set; }
    public int SwitchCostMinutes { get; set; } = 10;
}

/// <summary>A person's own switch cost for a context, learned from actuals; overrides the org default.</summary>
public sealed class UserContextSetting : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public Guid ContextId { get; init; }
    public int SwitchCostMinutes { get; set; }
}
