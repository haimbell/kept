using Kept.Core.Organisations;

namespace Kept.Core.Policies;

/// <summary>
/// A named client tier and its colour: Key, Standard and Other to start, renamed, added or removed (when unused) by an
/// admin. Policies, rules, CRM mappings and per-company picks refer to it by name.
/// </summary>
public sealed class ClientTier : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string Name { get; set; }

    /// <summary>One of <see cref="ClientTierColours.All"/>: a token name the UI maps to its palette.</summary>
    public string Colour { get; set; } = ClientTierColours.Neutral;

    /// <summary>Order in the picker; the first tier is the one suggestions propose.</summary>
    public int Position { get; set; }
}

public static class ClientTierColours
{
    public const string Accent = "accent";
    public const string Blue = "blue";
    public const string Neutral = "neutral";
    public const string Green = "green";
    public const string Amber = "amber";
    public const string Violet = "violet";
    public const string Rose = "rose";

    public static readonly IReadOnlyList<string> All = [Accent, Blue, Neutral, Green, Amber, Violet, Rose];

    /// <summary>The three every org starts with, in picker order.</summary>
    public static readonly IReadOnlyList<(string Name, string Colour)> Defaults = [("Key", Accent), ("Standard", Blue), ("Other", Neutral)];
}

/// <summary>
/// The tier an admin chose in Kept for one CRM company, keyed by the CRM's company id. Kept-side only: the CRM is
/// read-only, so this never writes back. It wins over the CRM's tier field and the domain rules.
/// </summary>
public sealed class ClientTierAssignment : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>The CRM's company id (<c>CrmRecord.ExternalId</c>). Survives a reconnect to the same CRM.</summary>
    public required string CompanyExternalId { get; init; }

    public required string Tier { get; set; }
    public Guid? SetByUserId { get; set; }
    public DateTimeOffset SetAt { get; set; }
}

/// <summary>Where a sender's tier came from, most explicit first.</summary>
public enum TierSource
{
    None = 0,

    /// <summary>A domain or email rule.</summary>
    Rule = 1,

    /// <summary>The CRM's tier field.</summary>
    Crm = 2,

    /// <summary>Chosen for the company in Kept.</summary>
    Kept = 3,
}
