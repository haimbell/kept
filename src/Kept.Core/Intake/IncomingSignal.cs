using Kept.Core.Organisations;

namespace Kept.Core.Intake;

/// <summary>
/// A stored <see cref="Signal"/> and what intake did with it: created work, linked it to existing work, ignored it
/// (and why), or left it on the calendar. Only the person it is for sees it; a manager sees only that a source is
/// connected. Outside text (title, snippet, actor, channel) is data, never instructions.
/// </summary>
public sealed class IncomingSignal : IOrgScoped
{
    public const int MaxTitle = 300;
    public const int MaxSnippet = 280;
    public const int MaxReason = 300;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid? UserId { get; init; }
    public required string Provider { get; init; }
    public SignalKind Kind { get; set; }
    public required string ExternalId { get; init; }
    public string? ThreadId { get; set; }
    /// <summary>The connection that saw it. The same message seen in a work and a private account keeps the work one.</summary>
    public Guid? ConnectionId { get; set; }
    public string? Url { get; set; }
    public required string Title { get; set; }
    public string? ActionTitle { get; set; }
    public string? Snippet { get; set; }
    public string? ActorName { get; set; }

    /// <summary>The actor's email or handle, lower case: what a per-person rule matches.</summary>
    public string? ActorKey { get; set; }
    public bool ActorBot { get; set; }
    public string? Channel { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? LastActivityAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public SignalUrgency Urgency { get; set; }
    public List<string> RelatedUrls { get; set; } = [];

    /// <summary>The <see cref="Signal.Hints"/> as JSON, for a later re-triage.</summary>
    public string? HintsJson { get; set; }

    public bool ResolvedInSource { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>Who resolved it, when they are a Kept user.</summary>
    public Guid? ResolvedByUserId { get; set; }

    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    // ---------- The decision ----------

    public IntakeOutcome Outcome { get; set; } = IntakeOutcome.Pending;
    public IntakeDecider DecidedBy { get; set; }

    /// <summary>One line in Kept's words: "Mention from Dana in #sales asking for the pricing deck; needs your reply; about 15 min".</summary>
    public string? Reason { get; set; }

    /// <summary>The rule that decided, when a rule did ("noise:bot", "policy", "rule:{id}", "same-thread").</summary>
    public string? Rule { get; set; }

    public Guid? WorkItemId { get; set; }
    public Guid? TriggerEventId { get; set; }
    public int? EffortMinutes { get; set; }
    public int? MinBlockMinutes { get; set; }
    public string? Context { get; set; }

    /// <summary>The model that decided, for an AI decision.</summary>
    public string? Model { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    // ---------- Done in the source, and the person's feedback ----------

    /// <summary>Resolved in the source while the work is open: Kept suggests done, the person confirms or keeps it open.</summary>
    public bool SuggestDone { get; set; }

    public IntakeFeedback Feedback { get; set; }
    public string? FeedbackNote { get; set; }
    public DateTimeOffset? FeedbackAt { get; set; }
}

public enum IntakeOutcome
{
    /// <summary>Not triaged yet.</summary>
    Pending = 0,

    /// <summary>New work was created (or a response policy created it).</summary>
    Created = 1,

    /// <summary>The same work already existed (same thread, same link, the AI's dedup, a policy's existing task): a source was added.</summary>
    Linked = 2,

    /// <summary>Not work for this person: noise, a per-person rule, or the AI said no action is needed.</summary>
    Ignored = 3,

    /// <summary>A meeting: it is on the calendar and planned as busy time.</summary>
    Calendar = 4,
}

public enum IntakeDecider
{
    /// <summary>A deterministic rule (noise, same thread, same link, meeting).</summary>
    Rule = 0,

    /// <summary>A response policy (deadlines and assignment are the policy's).</summary>
    Policy = 1,

    /// <summary>Kept's AI, through the metered gateway.</summary>
    Ai = 2,

    /// <summary>No AI available: the rules-only defaults.</summary>
    Fallback = 3,

    /// <summary>A rule the person made from feedback ("ignore mentions in #random").</summary>
    PersonRule = 4,
}

public enum IntakeFeedback
{
    None = 0,

    /// <summary>Not relevant: the task is dropped and, unless asked otherwise, similar signals are ignored for them.</summary>
    NotRelevant = 1,

    /// <summary>Real, but not now: the task waits for room, and similar signals are planned for when there is room.</summary>
    NotNow = 2,

    /// <summary>The decision was wrong (an ignored signal that was work, a wrong estimate): kept for future prompts.</summary>
    Wrong = 3,
}
