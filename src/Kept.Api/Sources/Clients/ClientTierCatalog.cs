using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Clients;

/// <summary>
/// The org's named tiers. An org with none yet (created after the migration, before setup seeds them) gets Key,
/// Standard and Other, plus any name its rules, policies or CRM records already use.
/// </summary>
public static class ClientTierCatalog
{
    private static readonly string[] CustomColours = [ClientTierColours.Violet, ClientTierColours.Green, ClientTierColours.Amber, ClientTierColours.Rose];

    public static async Task<List<ClientTier>> ListAsync(KeptDbContext db, CancellationToken ct)
    {
        var tiers = await db.ClientTiers.OrderBy(t => t.Position).ThenBy(t => t.Name).ToListAsync(ct);
        if (tiers.Count > 0)
        {
            return tiers;
        }

        var position = 0;
        foreach (var (name, colour) in ClientTierColours.Defaults)
        {
            tiers.Add(new ClientTier { Name = name, Colour = colour, Position = position++ });
        }

        foreach (var name in (await InUseAsync(db, ct)).Where(n => !tiers.Any(t => Same(t.Name, n))).Order())
        {
            tiers.Add(new ClientTier { Name = name, Colour = CustomColours[(position - 3) % CustomColours.Length], Position = position++ });
        }

        db.ClientTiers.AddRange(tiers);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request seeded them first.
            foreach (var t in tiers) db.Entry(t).State = EntityState.Detached;
            return await db.ClientTiers.OrderBy(t => t.Position).ThenBy(t => t.Name).ToListAsync(ct);
        }

        return tiers;
    }

    /// <summary>The tier with this name (any case), added at the end as a custom tier if there is none. For rules typed by hand.</summary>
    public static async Task<ClientTier> FindOrAddAsync(KeptDbContext db, string name, CancellationToken ct)
    {
        var tiers = await ListAsync(db, ct);
        if (tiers.FirstOrDefault(t => Same(t.Name, name)) is { } hit)
        {
            return hit;
        }

        var tier = new ClientTier
        {
            Name = name,
            Colour = CustomColours[Math.Max(0, tiers.Count - 3) % CustomColours.Length],
            Position = tiers.Count == 0 ? 0 : tiers.Max(t => t.Position) + 1,
        };
        db.ClientTiers.Add(tier);
        return tier;
    }

    public static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static async Task<List<string>> InUseAsync(KeptDbContext db, CancellationToken ct) =>
        (await db.ClientTierRules.AsNoTracking().Select(r => r.Tier).ToListAsync(ct))
            .Concat(await db.ResponsePolicies.AsNoTracking().Where(p => p.ClientTier != null).Select(p => p.ClientTier!).ToListAsync(ct))
            .Concat(await db.CrmRecords.AsNoTracking().Where(r => r.Tier != null).Select(r => r.Tier!).ToListAsync(ct))
            .Concat(await db.ClientTierAssignments.AsNoTracking().Select(a => a.Tier).ToListAsync(ct))
            .Select(n => n.Trim()).Where(n => n.Length is > 0 and <= 100)
            .DistinctBy(n => n.ToLowerInvariant()).ToList();
}
