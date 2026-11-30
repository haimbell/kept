using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// How persistently Kept reminds someone about tasks waiting for their reply. Kept ships Gentle, Firm and Relentless;
/// an admin may add, edit and delete levels and picks the org's default; a manager sets a person's level
/// (<see cref="ReminderAssignment"/>). The person sees their own level, read-only, in My settings → Notifications.
/// </summary>
public sealed class ReminderLevel : IOrgScoped
{
    public const int MaxNameLength = 60;

    /// <summary>Never more often than this: a reminder every minute is noise, not a nudge.</summary>
    public const int MinIntervalMinutes = 15;

    public const int MaxIntervalMinutes = 7 * 24 * 60;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>"gentle", "firm" or "relentless" for a level Kept shipped; null for one an admin added.</summary>
    public string? Key { get; init; }

    /// <summary>The admin's name for it; null keeps the shipped level's name, in each reader's language.</summary>
    public string? Name { get; set; }

    /// <summary>The bundled reminder goes out again this long after the last one while anything is still waiting.</summary>
    public int IntervalMinutes { get; set; }

    /// <summary>Also remind when one of the person's planned blocks ends (a natural pause).</summary>
    public bool AtBlockEnd { get; set; }

    /// <summary>Also send the reminder as a Slack DM, whatever channel the person chose, when Slack can reach them.</summary>
    public bool BySlack { get; set; }

    /// <summary>The org's default, for everyone without a level of their own. Exactly one per org.</summary>
    public bool IsDefault { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>What a new org starts with: Firm (hourly, and at the end of a block) is the default.</summary>
    public static IReadOnlyList<ReminderLevel> Shipped(Guid orgId, DateTimeOffset now) =>
    [
        new() { OrgId = orgId, Key = "gentle", IntervalMinutes = 3 * 60, AtBlockEnd = false, BySlack = false, CreatedAt = now },
        new() { OrgId = orgId, Key = "firm", IntervalMinutes = 60, AtBlockEnd = true, BySlack = false, IsDefault = true, CreatedAt = now.AddMilliseconds(1) },
        new() { OrgId = orgId, Key = "relentless", IntervalMinutes = 30, AtBlockEnd = true, BySlack = true, CreatedAt = now.AddMilliseconds(2) },
    ];
}

/// <summary>A person's reminder level, set by their manager (or an admin). No row: the org's default.</summary>
public sealed class ReminderAssignment : IOrgScoped
{
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public Guid LevelId { get; set; }
    public Guid? SetById { get; set; }
    public DateTimeOffset SetAt { get; set; } = DateTimeOffset.UtcNow;
}
