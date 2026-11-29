using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// What a person last saw of their plan, or was last told: taken when they open Today (day or week) and when their
/// morning message goes out. The next morning message reports only what differs from it. A snapshot rather than a
/// hash, because the message has to say what changed, not only that something did.
/// </summary>
public sealed class PlanSnapshot : IOrgScoped
{
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset TakenAt { get; set; }
    public List<PlanEntry> Entries { get; set; } = [];
}

/// <summary>
/// One thing in the plan: an open task of the person ("t:{id}") with when its next block starts and when it is due, or
/// a meeting ("e:{id}") with its start. Source is where a task came from: a provider ("gmail"), "person:{name}", or null.
/// </summary>
public sealed class PlanEntry
{
    public required string Key { get; set; }
    public required string Title { get; set; }
    public DateTimeOffset? Start { get; set; }
    public DateTimeOffset? Due { get; set; }
    public string? Source { get; set; }
    public bool Meeting { get; set; }
}
