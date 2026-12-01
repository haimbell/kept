using Kept.Core.Organisations;

namespace Kept.Core.Intake;

/// <summary>
/// Where a task came from: one row per source item (the Gmail thread, the Slack thread, the Confluence page). A task
/// the intake agent found in two systems has two sources and is still one task. Shown as source chips with deep links.
/// </summary>
public sealed class WorkItemSource : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid WorkItemId { get; init; }

    /// <summary>The signal that added it; null once the signal is gone (its connection was removed).</summary>
    public Guid? SignalId { get; set; }

    public required string Provider { get; init; }
    public required string ExternalId { get; init; }
    public string? ThreadId { get; set; }
    public string? Url { get; set; }

    /// <summary>The source item's title (outside text: data).</summary>
    public string? Title { get; set; }

    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A per-person intake rule, made from "not relevant / not now" feedback or the "ignore this kind" tool:
/// "ignore mentions in #random", "plan Jira issues from FIN when there is room". Every field set must match.
/// </summary>
public sealed class IntakeRule : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public required string Provider { get; init; }

    /// <summary>Null matches every kind from the provider.</summary>
    public SignalKind? Kind { get; init; }

    /// <summary>Matches the signal's channel (case-insensitive); null matches any.</summary>
    public string? Channel { get; init; }

    /// <summary>Matches the actor's email or handle; null matches anyone.</summary>
    public string? ActorKey { get; init; }

    public IntakeRuleAction Action { get; init; }

    /// <summary>"Ignore mentions in #random", in Kept's words.</summary>
    public required string Description { get; init; }

    public Guid? FromSignalId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public enum IntakeRuleAction
{
    /// <summary>Not my work: ignore.</summary>
    Ignore = 0,

    /// <summary>Real, but plan it for when there is room.</summary>
    Later = 1,
}
