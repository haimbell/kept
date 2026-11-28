using Kept.Core.Organisations;

namespace Kept.Core.Search;

/// <summary>
/// One searchable item (task, goal, policy, person, linked ticket, plan history entry), kept in sync by the application
/// whenever its source row is saved. The full-text vector is a generated column; the embedding (pgvector) is written
/// by the embedding job only when an embedding provider is configured. Visibility is checked against the source row
/// at query time, never stored here, so a change of owner can't leave a stale permission behind.
/// </summary>
public sealed class SearchDocument : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public SearchEntity EntityType { get; init; }
    public Guid EntityId { get; init; }

    /// <summary>"en", "he"… detected from the text, not the author's UI language.</summary>
    public required string Language { get; set; }
    public required string Title { get; set; }
    public string Body { get; set; } = "";

    /// <summary>Extra index terms (Hebrew words without their one-letter prefixes), so "דוח" finds "הדוח".</summary>
    public string Terms { get; set; } = "";

    /// <summary>The text changed since the last embedding.</summary>
    public bool EmbeddingStale { get; set; } = true;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum SearchEntity
{
    Task = 0,
    Goal = 1,
    Policy = 2,
    Person = 3,
    ExternalItem = 4,
    PlanEvent = 5,
}
