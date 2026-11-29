using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// A weekly or monthly responsibility with a variable budget. The scheduler reserves the minimum first,
/// then grows toward target and maximum while time remains.
/// </summary>
public sealed class RecurringWork : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid OwnerId { get; set; }
    public required string Title { get; set; }
    public Cadence Cadence { get; set; } = Cadence.Weekly;
    public int MinMinutes { get; set; }
    public int TargetMinutes { get; set; }
    public int MaxMinutes { get; set; }
    public Horizon Horizon { get; set; } = Horizon.ThisWeek;
    public int Rank { get; set; } = WorkItem.DefaultRank;
    public Guid? ContextId { get; set; }
    public int MinBlockMinutes { get; set; } = 30;
    public bool Active { get; set; } = true;
    public List<string> Tags { get; set; } = [];

    /// <summary>What it is for, in the owner's words ("call the three accounts renewing this quarter"). Optional.</summary>
    public string? Note { get; set; }

    /// <summary>Where the work lives (a CRM view, a doc, a board). Optional, http(s) only.</summary>
    public string? Link { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public enum Cadence
{
    Weekly = 0,
    Monthly = 1,
}
