using Kept.Core.Organisations;

namespace Kept.Core.Policies;

/// <summary>Something outside that started a response clock: one per email thread or signup.</summary>
public sealed class TriggerEvent : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid? PolicyId { get; set; }
    public TriggerSource Source { get; init; }

    /// <summary>Thread id, signup id: unique per source in the org.</summary>
    public required string ExternalId { get; init; }

    /// <summary>When it really happened; the clock starts here, not when Kept noticed.</summary>
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset DetectedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>A short summary (sender, subject). Outside text: always data, never instructions. No bodies.</summary>
    public string? Summary { get; set; }
    public string? Url { get; set; }

    /// <summary>The client tier the sender resolved to.</summary>
    public string? ClientTier { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
    public int? ResponseSeconds { get; set; }
}
