using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// An integration: org-level (GitHub app, shared inbox) or a person's own (their calendar, their mailbox).
/// Credentials are encrypted at rest with Data Protection (see <c>ISecretProtector</c>); never store plaintext.
/// </summary>
public sealed class Connection : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>"google-calendar", "gmail", "github", "jira", "webhook", "twenty"…</summary>
    public required string Provider { get; init; }
    public ConnectionScope Scope { get; init; }

    /// <summary>The person, for user-scoped connections.</summary>
    public Guid? UserId { get; init; }

    public Guid ConnectedById { get; init; }
    /// <summary>The account or workspace: a Google connection's account email ("maya@gmail.com").</summary>
    public required string DisplayName { get; set; }

    /// <summary>
    /// The person's own name for the account ("Work", "Personal", "Side project"), shown on chips, panels and the
    /// sources strip so two Google accounts can be told apart. Null for connections that don't need one.
    /// </summary>
    public string? Label { get; set; }

    /// <summary>
    /// Private: what Kept finds through it (a personal mailbox, a personal calendar) is the owner's alone. Managers,
    /// team views, search and anyone else see it only as busy time, never a subject, sender or detail.
    /// </summary>
    public bool Private { get; set; }
    public string? CredentialsCiphertext { get; set; }
    public string? SyncCursor { get; set; }
    public ConnectionStatus Status { get; set; } = ConnectionStatus.Active;
    public DateTimeOffset ConnectedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSyncedAt { get; set; }

    /// <summary>When the provider last told Kept something changed (a webhook), for the connection's status line.</summary>
    public DateTimeOffset? LastEventAt { get; set; }

    /// <summary>
    /// Conversations a webhook said changed, comma-separated (Slack: DM and group DM ids), read first at the next sync
    /// and then cleared. Kept apart from <see cref="SyncCursor"/>: a webhook appends while a sync may be running, and
    /// the sync never overwrites it.
    /// </summary>
    public string? PendingReads { get; set; }

    public const int PendingReadsMaxLength = 2000;

    /// <summary>
    /// A sample source ("Try with sample data"): a generator stands in for the provider, and everything Kept made from
    /// it is removed with one click. Shown with a Sample badge wherever the connection appears.
    /// </summary>
    public bool IsSample { get; init; }
}

public enum ConnectionScope
{
    Org = 0,
    User = 1,
}

public enum ConnectionStatus
{
    Active = 0,
    NeedsAttention = 1,
    Disconnected = 2,
}
