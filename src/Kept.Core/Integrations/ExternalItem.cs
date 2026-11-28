using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>A thin link to the GitHub issue or Jira ticket a task points to. No workflow fields are copied.</summary>
public sealed class ExternalItem : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid? ConnectionId { get; init; }
    public required string Provider { get; init; }

    /// <summary>"FIN-230", "kept#42".</summary>
    public required string ExternalId { get; init; }
    public required string Url { get; set; }
    public string? Title { get; set; }

    /// <summary>The source's own state, as last synced ("In progress", "closed").</summary>
    public string? State { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
}
