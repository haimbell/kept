using Kept.Core.Organisations;

namespace Kept.Core.Alerts;

/// <summary>
/// Something a person must act on: a new policy task with its slot, a target passed, a deadline at risk, an
/// unassigned mission, a reply that looks like it closes a task. Stored for the app and for delivery channels.
/// </summary>
public sealed class Alert : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public AlertLevel Level { get; init; }
    public AlertKind Kind { get; init; }
    public Guid? WorkItemId { get; init; }
    public Guid? TriggerEventId { get; init; }

    /// <summary>Dedupes repeating checks: one alert per (person, task, kind, step).</summary>
    public string? Step { get; init; }

    /// <summary>A short line in Kept's own words; names in it come from outside and are data.</summary>
    public required string Text { get; init; }
    public DateTimeOffset? SlotStart { get; init; }
    public DateTimeOffset? SlotEnd { get; init; }
    public DateTimeOffset? DueAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>Act now interrupts; today is bundled; digest waits for the morning message.</summary>
public enum AlertLevel
{
    ActNow = 0,
    Today = 1,
    Digest = 2,
}

public enum AlertKind
{
    PolicyTask = 0,
    TargetPassed = 1,
    DeadlineAtRisk = 2,
    Escalated = 3,
    UnassignedMission = 4,
    MissionUnclaimed = 5,
    Missed = 6,
    ReplyDetected = 7,

    /// <summary>A source says it is done (the box ticked, the thread answered): Kept suggests done, the person confirms.</summary>
    DoneInSource = 8,
}
