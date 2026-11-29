using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// A question Kept asks a person about one of their own planned task blocks, and their answer: at the block's start
/// ("starting now?"), at its planned end when they started and aren't done ("done?"), and when a started block ran
/// past its end into the next one ("push the next one?"). At most one is pending per person; a newer one replaces it.
/// Unique per person and <see cref="Key"/>, so the same moment is asked about once. It goes out through the
/// <see cref="Notification"/> outbox (push, Slack DM or both); the answer comes back with a single-use token whose
/// hash is <see cref="TokenHash"/>.
/// </summary>
public sealed class CheckIn : IOrgScoped
{
    public const int MaxKeyLength = 120;
    public const int MaxAnswerLength = 16;
    public const int MaxSlackIdLength = 40;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public CheckInKind Kind { get; init; }

    /// <summary>"start:{task}:{yyyyMMddHHmm}", "end:…", "late:{task}:{next}:{…}": the moment it is about.</summary>
    public required string Key { get; init; }

    /// <summary>The task the block is for (the one running over, for <see cref="CheckInKind.Late"/>).</summary>
    public Guid WorkItemId { get; init; }

    public DateTimeOffset BlockStart { get; init; }
    public DateTimeOffset BlockEnd { get; init; }

    /// <summary>Late only: the next task, its planned start, and where "Yes" moves it.</summary>
    public Guid? NextWorkItemId { get; init; }
    public DateTimeOffset? NextStart { get; init; }
    public DateTimeOffset? NextEnd { get; init; }
    public DateTimeOffset? ProposedAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>After this the token no longer works and the question is closed as expired.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    public CheckInState State { get; set; } = CheckInState.Pending;

    /// <summary>The action id the person chose ("start", "later15", "done"…).</summary>
    public string? Answer { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    /// <summary>Where the answer came from: push, slack or app.</summary>
    public string? AnsweredVia { get; set; }

    /// <summary>SHA-256 (hex) of the single-use token sent with it; set when it is delivered.</summary>
    public string? TokenHash { get; set; }

    /// <summary>The Slack DM it was posted as, so it can be updated after an answer.</summary>
    public string? SlackChannel { get; set; }

    public string? SlackTs { get; set; }
}

public enum CheckInKind
{
    /// <summary>"Acme renewal prep — starting now?" Start / In 15 min / Skip today.</summary>
    Start = 0,

    /// <summary>"Done with Acme renewal prep?" Done / Need 30 more / Move to later.</summary>
    End = 1,

    /// <summary>"Running over — push Globex reply to 10:45?" Yes / Pick another time.</summary>
    Late = 2,
}

public enum CheckInState
{
    Pending = 0,
    Answered = 1,

    /// <summary>Not answered in time, or no longer true (started, finished or moved from the app).</summary>
    Expired = 2,

    /// <summary>A newer check-in took its place.</summary>
    Superseded = 3,
}
