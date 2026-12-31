using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// The push outbox: one row per thing worth telling a person (an Act now alert, an item that needs them), unique per
/// person and <see cref="Key"/> so it is sent at most once. The notify job fills it, waits out a burst, holds it through
/// quiet hours and sends what is still pending as one push per person.
/// </summary>
public sealed class Notification : IOrgScoped
{
    public const int MaxKeyLength = 80;
    public const int MaxTitleLength = 300;
    public const int MaxBodyLength = 300;
    public const int MaxUrlLength = 300;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public NotificationType Type { get; init; }

    /// <summary>What it is about: "alert:{id}", "mission:{task}", "accept:{task}", "missed:{commitment}", "nofit:{miss}", "checkin:{id}".</summary>
    public required string Key { get; init; }

    /// <summary>The task's title; it comes from outside and is data.</summary>
    public required string Title { get; init; }

    /// <summary>One line in Kept's words, already in the person's language ("Due 14:00").</summary>
    public required string Body { get; init; }

    /// <summary>Where a click opens, inside the app ("/today?attention=u:…").</summary>
    public required string Url { get; init; }

    /// <summary>An Act now from a policy that may interrupt outside working hours.</summary>
    public bool OutsideHours { get; init; }

    /// <summary>When the thing happened (the alert, the task, the due time); a burst is judged on this.</summary>
    public DateTimeOffset At { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentAt { get; set; }
    public NotificationOutcome Outcome { get; set; } = NotificationOutcome.Pending;
}

public enum NotificationType
{
    /// <summary>A key-client item, an escalation or a deadline at risk: interrupts.</summary>
    ActNow = 0,

    /// <summary>A mission to claim, a task to accept, a missed commitment: what Today's "need you" strip lists.</summary>
    NeedsYou = 1,

    /// <summary>The start-of-day message.</summary>
    Morning = 2,

    /// <summary>A question about one of the person's own planned blocks (<see cref="CheckIn"/>), with answer buttons.</summary>
    CheckIn = 3,
}

public enum NotificationOutcome
{
    Pending = 0,
    Sent = 1,

    /// <summary>Reached no device: the person has none left, or every push service refused it.</summary>
    NotDelivered = 2,

    /// <summary>The person turned this type off before it went out.</summary>
    Off = 3,

    /// <summary>Handled before it went out (claimed, accepted, read), so it was dropped.</summary>
    Stale = 4,
}
