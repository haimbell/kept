using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// The start-of-day message, one per person per local date (unique), so a rerun of the morning job never sends a
/// second one. Shown once at the top of Today until dismissed, and pushed when the person has Morning on.
/// </summary>
public sealed class MorningMessage : IOrgScoped
{
    public const int MaxTextLength = 600;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }

    /// <summary>The person's local date it is for.</summary>
    public DateOnly Date { get; init; }

    /// <summary>The line as Today shows it, in the person's language; task titles in it are data.</summary>
    public required string Text { get; init; }

    /// <summary>Something changed since the snapshot (otherwise it names the first block, or that nothing is planned).</summary>
    public bool Changed { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DismissedAt { get; set; }
}
