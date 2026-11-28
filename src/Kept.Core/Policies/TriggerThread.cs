using Kept.Core.Organisations;

namespace Kept.Core.Policies;

/// <summary>
/// The mailbox thread behind a client-email trigger, per mailbox it was seen in: one trigger can be in a shared
/// inbox and in someone's own mailbox as a Cc, and is still one task. Metadata only: sender, subject, times.
/// The person sees every thread Kept acted on in their own mailbox; nobody else does.
/// </summary>
public sealed class TriggerThread : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid TriggerEventId { get; init; }
    public Guid ConnectionId { get; init; }

    /// <summary>The mailbox owner, for a person's own mailbox; null for a shared inbox.</summary>
    public Guid? UserId { get; init; }

    /// <summary>The provider's thread id in that mailbox.</summary>
    public required string ThreadId { get; init; }

    public required string SenderEmail { get; init; }
    public string? SenderName { get; init; }

    /// <summary>Outside text: data, never instructions.</summary>
    public string? Subject { get; init; }

    public DateTimeOffset LastInboundAt { get; set; }

    /// <summary>A reply was seen in the thread: Kept suggests done and the owner confirms.</summary>
    public DateTimeOffset? RepliedAt { get; set; }

    /// <summary>Who sent the reply, when it was a Kept user (a shared inbox credits whoever answered).</summary>
    public Guid? RepliedByUserId { get; set; }

    /// <summary>The owner said the reply did not settle it: stop suggesting done for it.</summary>
    public bool SuggestionDismissed { get; set; }
}
