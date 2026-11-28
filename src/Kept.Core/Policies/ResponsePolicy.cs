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
    public PolicyStatus Status { get; set; } = PolicyStatus.Draft;

    public TriggerSource Source { get; set; }

    /// <summary>Limits the policy to a client tier ("Key account"); null means all clients.</summary>
    public string? ClientTier { get; set; }

    /// <summary>Also run the AI wording check for senders the CRM doesn't know (metered).</summary>
    public bool CheckWording { get; set; }

    public AssignmentStrategy Assignment { get; set; } = AssignmentStrategy.CrmOwner;
    public Guid? NamedUserId { get; set; }

    /// <summary>For <see cref="AssignmentStrategy.ByRole"/>: the job role that may take it.</summary>
    public string? EligibleRole { get; set; }

    /// <summary>Explicit eligible members; empty means everyone the strategy allows.</summary>
    public List<Guid> EligibleUserIds { get; set; } = [];

    public Guid? BackupUserId { get; set; }

    /// <summary>Working minutes from the event to the target and to the deadline.</summary>
    public int TargetMinutes { get; set; }
    public int DeadlineMinutes { get; set; }
    public PolicyClock Clock { get; set; } = PolicyClock.OwnerWorkingHours;

    /// <summary>Task template.</summary>
    public int? TaskEffortSeconds { get; set; }
    public int TaskMinBlockMinutes { get; set; } = 15;
    public Guid? TaskContextId { get; set; }

    public List<EscalationStep> Escalation { get; set; } = [];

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
}

public enum AssignmentStrategy
{
    NamedPerson = 0,
    CrmOwner = 1,
    RoundRobin = 2,
    LeastLoaded = 3,
    ByRole = 4,
}

public enum PolicyClock
{
    OwnerWorkingHours = 0,
    BusinessDays = 1,
}
