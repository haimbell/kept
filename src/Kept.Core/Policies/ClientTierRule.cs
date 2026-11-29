using Kept.Core.Organisations;

namespace Kept.Core.Policies;

/// <summary>
/// Maps a sender to a client tier: a domain ("brightpath.com", subdomains included) or an exact email. The fallback:
/// a tier chosen in Kept for the sender's CRM company wins, then the CRM's tier field, then these rules.
/// </summary>
public sealed class ClientTierRule : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public required string Pattern { get; set; }
    public required string Tier { get; set; }
    public string? CrmOverrideField { get; set; }
}

public static class ClientTiers
{
    /// <summary>The tier for a sender: an exact email rule beats a domain rule; a longer domain beats a shorter one.</summary>
    public static string? Resolve(string email, IEnumerable<ClientTierRule> rules, string? crmTier = null) =>
        Resolve(email, rules, crmTier, keptTier: null).Tier;

    /// <summary>
    /// The tier and where it came from: a pick in Kept for the sender's company, else the CRM's tier field, else the
    /// most specific rule. An explicit choice beats a synced field, and a synced field beats a pattern.
    /// </summary>
    public static (string? Tier, TierSource Source) Resolve(string email, IEnumerable<ClientTierRule> rules, string? crmTier, string? keptTier) =>
        Pick(keptTier, crmTier, string.IsNullOrWhiteSpace(keptTier) && string.IsNullOrWhiteSpace(crmTier) ? RuleTier(email, rules) : null);

    /// <summary>The precedence on its own: a pick in Kept, else the CRM's field, else the rule's tier.</summary>
    public static (string? Tier, TierSource Source) Pick(string? keptTier, string? crmTier, string? ruleTier)
    {
        if (!string.IsNullOrWhiteSpace(keptTier))
        {
            return (keptTier, TierSource.Kept);
        }

        if (!string.IsNullOrWhiteSpace(crmTier))
        {
            return (crmTier, TierSource.Crm);
        }

        return string.IsNullOrWhiteSpace(ruleTier) ? (null, TierSource.None) : (ruleTier, TierSource.Rule);
    }

    /// <summary>The most specific rule's tier for a sender, or null.</summary>
    public static string? RuleTier(string email, IEnumerable<ClientTierRule> rules)
    {
        var address = email.Trim().ToLowerInvariant();
        var at = address.LastIndexOf('@');
        if (at < 0)
        {
            return null;
        }

        var domain = address[(at + 1)..];
        string? best = null;
        var bestScore = -1;
        foreach (var rule in rules)
        {
            var pattern = rule.Pattern.Trim().ToLowerInvariant().TrimStart('*').TrimStart('@');
            int score;
            if (rule.Pattern.Contains('@') && !rule.Pattern.TrimStart('*').StartsWith('@'))
            {
                score = pattern == address ? 10_000 : -1;
            }
            else if (domain == pattern || domain.EndsWith("." + pattern, StringComparison.Ordinal))
            {
                score = pattern.Length;
            }
            else
            {
                score = -1;
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = rule.Tier;
            }
        }

        return best;
    }
}
