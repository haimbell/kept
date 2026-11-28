using Kept.Core.Organisations;

namespace Kept.Core.Policies;

/// <summary>
/// Maps a sender to a client tier: a domain ("brightpath.com", subdomains included) or an exact email.
/// If <see cref="CrmOverrideField"/> is set and the CRM has a value in that field for the sender, the CRM wins.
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
    public static string? Resolve(string email, IEnumerable<ClientTierRule> rules, string? crmTier = null)
    {
        if (!string.IsNullOrWhiteSpace(crmTier))
        {
            return crmTier;
        }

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
