using Kept.Core.Integrations;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Policies;

/// <summary>Who a sender is: a client (and which tier, which account owner) or one of us.</summary>
public sealed record ClientMatch(bool IsClient, string? Tier, Guid? CrmOwnerId, string? Company, bool Internal, TierSource TierSource = TierSource.None);

/// <summary>
/// Classifies senders and attendees for the current org: our own domains, the CRM (a known contact or company
/// domain) and the tiers. A tier chosen in Kept for the company wins, then the CRM's tier field, then the admin's
/// domain and email rules. Loaded once per scope.
/// </summary>
public sealed class ClientResolver(KeptDbContext db)
{
    /// <summary>Webmail domains are never "our domain", even when someone signed up with one.</summary>
    private static readonly HashSet<string> PublicDomains = ["gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "live.com", "yahoo.com", "icloud.com", "me.com", "proton.me", "protonmail.com", "aol.com", "gmx.com"];

    private List<ClientTierRule> _rules = [];
    private Dictionary<string, CrmRecord> _people = [];
    private Dictionary<string, CrmRecord> _companies = [];
    private Dictionary<string, CrmRecord> _companiesById = [];
    private Dictionary<string, string> _picks = [];
    private HashSet<string> _orgDomains = [];
    private HashSet<string> _orgEmails = [];
    private bool _loaded;

    public IReadOnlySet<string> OrgDomains => _orgDomains;

    public async Task LoadAsync(CancellationToken ct)
    {
        if (_loaded)
        {
            return;
        }

        _rules = await db.ClientTierRules.AsNoTracking().ToListAsync(ct);
        _picks = await db.ClientTierAssignments.AsNoTracking().ToDictionaryAsync(a => a.CompanyExternalId, a => a.Tier, ct);
        var crm = await db.CrmRecords.AsNoTracking().ToListAsync(ct);
        _people = crm.Where(r => r.Kind == CrmRecordKind.Person).SelectMany(r => r.Emails.Select(e => (e, r))).DistinctBy(x => x.e).ToDictionary(x => x.e, x => x.r);
        _companies = crm.Where(r => r.Kind == CrmRecordKind.Company && r.Domain is not null).DistinctBy(r => r.Domain).ToDictionary(r => r.Domain!, r => r);
        _companiesById = crm.Where(r => r.Kind == CrmRecordKind.Company).DistinctBy(r => (r.ConnectionId, r.ExternalId)).ToDictionary(r => r.ExternalId, r => r);

        var orgId = db.CurrentOrgId;
        var emails = await db.Users.AsNoTracking().Where(u => u.OrgId == orgId && u.Email != null).Select(u => u.Email!).ToListAsync(ct);
        _orgEmails = [.. emails.Select(e => e.ToLowerInvariant())];
        _orgDomains = [.. _orgEmails.Select(e => e[(e.LastIndexOf('@') + 1)..]).Where(d => !PublicDomains.Contains(d))];
        _loaded = true;
    }

    public bool IsOurs(string email)
    {
        var e = email.ToLowerInvariant();
        return _orgEmails.Contains(e) || _orgDomains.Contains(e[(e.LastIndexOf('@') + 1)..]);
    }

    public ClientMatch Resolve(string email)
    {
        var address = email.Trim().ToLowerInvariant();
        if (IsOurs(address))
        {
            return new ClientMatch(false, null, null, null, Internal: true);
        }

        CrmRecord? person = _people.GetValueOrDefault(address);
        CrmRecord? company = person?.CompanyExternalId is { } cid ? _companiesById.GetValueOrDefault(cid) : null;
        company ??= CompanyByDomain(address[(address.LastIndexOf('@') + 1)..]);

        var crmTier = person?.Tier ?? company?.Tier;
        var picked = company is not null ? _picks.GetValueOrDefault(company.ExternalId) : null;
        var (tier, source) = ClientTiers.Resolve(address, _rules, crmTier, picked);
        var known = person is not null || company is not null;
        return new ClientMatch(known || tier is not null, tier, person?.OwnerUserId ?? company?.OwnerUserId, company?.Name, Internal: false, source);
    }

    /// <summary>The CRM company a sender belongs to: their contact's company, else the company with their domain.</summary>
    public CrmRecord? CompanyOf(string email)
    {
        var address = email.Trim().ToLowerInvariant();
        var person = _people.GetValueOrDefault(address);
        return (person?.CompanyExternalId is { } cid ? _companiesById.GetValueOrDefault(cid) : null)
            ?? CompanyByDomain(address[(address.LastIndexOf('@') + 1)..]);
    }

    /// <summary>Who to search the mailbox for: every rule pattern, CRM company domain and CRM contact, plus policy filters.</summary>
    public IReadOnlyCollection<string> SenderPatterns(IEnumerable<string> extra)
    {
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _rules) all.Add(r.Pattern.Trim());
        foreach (var d in _companies.Keys) all.Add(d);
        foreach (var p in _people.Keys.Where(p => !_companies.ContainsKey(p[(p.LastIndexOf('@') + 1)..]))) all.Add(p);
        foreach (var x in extra) all.Add(x.Trim());
        all.RemoveWhere(p => p.Length == 0);
        return all;
    }

    private CrmRecord? CompanyByDomain(string domain)
    {
        for (var d = domain; d.Contains('.'); d = d[(d.IndexOf('.') + 1)..])
        {
            if (_companies.TryGetValue(d, out var hit))
            {
                return hit;
            }
        }

        return null;
    }
}
