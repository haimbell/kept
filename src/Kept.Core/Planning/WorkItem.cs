namespace Kept.Core.Planning;

/// <summary>
/// A piece of work someone does, or nobody yet (an unassigned mission anyone in the org can claim).
/// Kept plans the time for it; the tracker or inbox it came from stays the source of truth.
/// </summary>
public sealed class WorkItem
{
    public const int MinPriority = 1;
    public const int MaxPriority = 10;
    public const int MaxEffortSeconds = 7 * 24 * 3600;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid? OwnerId { get; set; }
    public Guid CreatedById { get; init; }

    public required string Title { get; set; }
    public string? Notes { get; set; }

    /// <summary>1 (lowest) to 10 (highest): wider than the usual 1–4 so close calls can be told apart.</summary>
    public int Priority { get; set; } = 5;

    /// <summary>The least time it takes, from seconds (a one-line reply) to days.</summary>
    public int EffortSeconds { get; set; }

    public DateTimeOffset? DueAt { get; set; }
    public WorkStatus Status { get; set; }
    public List<string> Tags { get; set; } = [];

    /// <summary>Where it came from (an email, an issue, a ticket), so one click gets back to it.</summary>
    public string? SourceUrl { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

public enum WorkStatus
{
    Open = 0,
    Done = 1,
    Dropped = 2,
}
