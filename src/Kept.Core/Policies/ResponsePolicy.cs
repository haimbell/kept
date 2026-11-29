using Kept.Core.Organisations;

namespace Kept.Core.Policies;

/// <summary>
/// How fast a kind of outside event must be answered (client email, signup), who owns it, and how it escalates.
/// Kept detects the trigger, creates the task with its target and deadline and places it ahead of flexible work.
/// </summary>
public sealed class ResponsePolicy : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string Name { get; set; }

    /// <summary>The URL key of a webhook policy: <c>POST /api/hooks/signup/{Key}</c>. Unique across the install.</summary>
    public string? Key { get; set; }

    /// <summary>The template it was added from ("key-client-email"); null for a policy made from scratch. Marks the template as added.</summary>
    public string? TemplateKey { get; set; }

    public PolicyStatus Status { get; set; } = PolicyStatus.Draft;

    public TriggerSource Source { get; set; }

    /// <summary>Limits the policy to a client tier ("Key account"); null means all clients.</summary>
    public string? ClientTier { get; set; }

    /// <summary>Also run the AI wording check for senders the CRM doesn't know (metered).</summary>
    public bool CheckWording { get; set; }

    /// <summary>Extra senders that trigger this policy even when they are not a known client: domains or emails.</summary>
    public List<string> SenderFilters { get; set; } = [];

    /// <summary>For shared-inbox policies: the org-level mailbox connection (support@) it watches; null means any.</summary>
    public Guid? SharedInboxConnectionId { get; set; }

    public AssignmentStrategy Assignment { get; set; } = AssignmentStrategy.CrmOwner;
    public Guid? NamedUserId { get; set; }

    /// <summary>For <see cref="AssignmentStrategy.ByRole"/>: the job role that may take it.</summary>
    public string? EligibleRole { get; set; }

    /// <summary>Explicit eligible members; empty means everyone the strategy allows.</summary>
    public List<Guid> EligibleUserIds { get; set; } = [];

    public Guid? BackupUserId { get; set; }

    /// <summary>The round robin cursor: who got the previous task.</summary>
    public Guid? LastAssignedUserId { get; set; }

    /// <summary>Working minutes from the event to the target and to the deadline.</summary>
    public int TargetMinutes { get; set; }
    public int DeadlineMinutes { get; set; }
    public PolicyClock Clock { get; set; } = PolicyClock.OwnerWorkingHours;

    /// <summary>Task template.</summary>
    public int? TaskEffortSeconds { get; set; }
    public int TaskMinBlockMinutes { get; set; } = 15;
    public Guid? TaskContextId { get; set; }

    public List<EscalationStep> Escalation { get; set; } = [];

    /// <summary>Its Act now pushes may reach people outside their working hours (quiet hours otherwise hold them).</summary>
    public bool NotifyOutsideHours { get; set; }

    /// <summary>For webhook triggers: the shared secret, encrypted with Data Protection.</summary>
    public string? WebhookSecretCiphertext { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class EscalationStep
{
    /// <summary>Share of the deadline gone when this fires (100 = at the deadline).</summary>
    public int AtPercent { get; set; }
    public EscalationAudience Notify { get; set; }
}

public enum EscalationAudience
{
    Owner = 0,
    OwnerAndManager = 1,
    Manager = 2,
}

public enum PolicyStatus
{
    Draft = 0,
    On = 1,
    Off = 2,
}

public enum TriggerSource
{
    Mailbox = 0,
    Webhook = 1,
    SharedInbox = 2,

    /// <summary>A Slack direct message or mention waiting for the person's reply.</summary>
    Slack = 3,
}

public enum AssignmentStrategy
{
    NamedPerson = 0,
    CrmOwner = 1,
    RoundRobin = 2,
    LeastLoaded = 3,
    ByRole = 4,

    /// <summary>Always an unassigned mission: every eligible member and the manager are alerted; first claim wins.</summary>
    Unassigned = 5,

    /// <summary>
    /// The person the message was sent to or who was mentioned (a Slack DM or mention, the mailbox owner). Only they can
    /// answer it, so it stays theirs even when their day is full: capacity picks the slot, not the person.
    /// </summary>
    Recipient = 6,
}

public enum PolicyClock
{
    OwnerWorkingHours = 0,
    BusinessDays = 1,
}

public static class TriggerSources
{
    /// <summary>The source chip kind of a trigger: "webhook", "slack" or "email".</summary>
    public static string ChipKind(TriggerSource source) => source switch
    {
        TriggerSource.Webhook => "webhook",
        TriggerSource.Slack => "slack",
        _ => "email",
    };
}
