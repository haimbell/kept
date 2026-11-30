using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// A task someone else gave a person, waiting for their reply, and what happened to it: when it started waiting,
/// whether they have seen it (opened the push or the task: a signal only, it doesn't clear anything), how many
/// reminders went out, and their reply. Any reply clears it: Accept, Pick a time, or Can't by then with a reason.
/// One row per task and person (handed to someone else, it waits for them anew). Their manager sees it on Team;
/// the person never sees the count.
/// </summary>
public sealed class TaskAcceptance : IOrgScoped
{
    public const int MaxViaLength = 10;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid WorkItemId { get; init; }
    public Guid UserId { get; init; }

    /// <summary>When Kept first found it waiting (about when it was given).</summary>
    public DateTimeOffset WaitingSince { get; init; }

    public DateTimeOffset? SeenAt { get; set; }

    /// <summary>"push" (opened from a notification), "app" or "chat" (read through the person's chatbot).</summary>
    public string? SeenVia { get; set; }

    /// <summary>Reminders that included it, the first push not counted.</summary>
    public int Reminders { get; set; }

    public DateTimeOffset? LastRemindedAt { get; set; }

    public AcceptanceReply? Reply { get; set; }
    public DateTimeOffset? RepliedAt { get; set; }

    /// <summary>SHA-256 (hex) of the single-use token behind the push's Accept button; set when it is sent.</summary>
    public string? TokenHash { get; set; }

    public DateTimeOffset? TokenExpiresAt { get; set; }
}

public enum AcceptanceReply
{
    /// <summary>Took it at the time Kept proposed.</summary>
    Accepted = 0,

    /// <summary>Took it at a time of their own.</summary>
    PickedTime = 1,

    /// <summary>Can't do it by then: the reason goes to their manager and the task back to whoever gave it.</summary>
    CantByThen = 2,
}
