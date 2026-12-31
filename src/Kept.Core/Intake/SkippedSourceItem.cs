using Kept.Core.Organisations;

namespace Kept.Core.Intake;

/// <summary>
/// An item an org connection read but gave to no one: a Fireflies action item for a client, a group ("Quillon Team") or
/// a name Kept can't tell apart. Never intake's: kept only so the connection's feed shows everything that came in.
/// Each read replaces the rows for what it read again.
/// </summary>
public sealed class SkippedSourceItem : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid ConnectionId { get; init; }
    public required string Provider { get; init; }

    /// <summary>The item in its source, stable across reads ("{meeting}:{hash}").</summary>
    public required string ExternalId { get; init; }

    /// <summary>Outside text: the item's words.</summary>
    public required string Title { get; init; }

    /// <summary>Where it was found: the meeting's title.</summary>
    public string? Channel { get; init; }

    /// <summary>The group the read was in (a meeting's id), so a read replaces just what it saw again.</summary>
    public string? GroupId { get; init; }

    public string? Url { get; init; }

    /// <summary>Who the source said it was for ("Quillon Team", "Dave Long").</summary>
    public string? For { get; init; }

    /// <summary>Why it went to no one, in a line.</summary>
    public required string Reason { get; init; }

    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset SeenAt { get; init; }
}
