namespace Kept.Core.Policies;

/// <summary>Picks the response policy for a trigger. Pure.</summary>
public static class PolicyMatch
{
    /// <summary>
    /// The policy for a sender from a mailbox or shared inbox: a policy for the sender's own tier beats one for all
    /// clients, and a sender filter match counts for senders who are not clients. Only policies that are on.
    /// </summary>
    /// <param name="isClient">The sender is a client (a tier rule or a CRM record matched).</param>
    /// <param name="sharedInboxConnectionId">The shared mailbox it arrived in; null for a person's own mailbox.</param>
    public static ResponsePolicy? ForSender(IEnumerable<ResponsePolicy> policies, string senderEmail, string? tier, bool isClient, Guid? sharedInboxConnectionId)
    {
        var source = sharedInboxConnectionId is null ? TriggerSource.Mailbox : TriggerSource.SharedInbox;
        var candidates = policies
            .Where(p => p.Status == PolicyStatus.On && p.Source == source)
            .Where(p => source == TriggerSource.Mailbox || p.SharedInboxConnectionId is null || p.SharedInboxConnectionId == sharedInboxConnectionId)
            .ToList();

        var byTier = candidates.FirstOrDefault(p => p.ClientTier is not null && tier is not null && string.Equals(p.ClientTier, tier, StringComparison.OrdinalIgnoreCase));
        if (byTier is not null)
        {
            return byTier;
        }

        var byFilter = candidates.FirstOrDefault(p => p.SenderFilters.Any(f => SenderMatches(senderEmail, f)));
        if (byFilter is not null)
        {
            return byFilter;
        }

        return isClient ? candidates.Where(p => p.ClientTier is null && p.SenderFilters.Count == 0).OrderBy(p => p.TargetMinutes).FirstOrDefault() : null;
    }

    /// <summary>"brightpath.com" matches the domain and its subdomains; "lina@brightpath.com" only that address.</summary>
    public static bool SenderMatches(string email, string pattern)
    {
        var address = email.Trim().ToLowerInvariant();
        var p = pattern.Trim().ToLowerInvariant().TrimStart('*');
        if (p.Length == 0)
        {
            return false;
        }

        if (p.Contains('@') && !p.StartsWith('@'))
        {
            return address == p;
        }

        p = p.TrimStart('@');
        var domain = address[(address.LastIndexOf('@') + 1)..];
        return domain == p || domain.EndsWith("." + p, StringComparison.Ordinal);
    }

    /// <summary>A URL key from a policy name: "New signup outreach" becomes "new-signup-outreach".</summary>
    public static string Slug(string name)
    {
        var chars = name.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "policy" : slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }
}
