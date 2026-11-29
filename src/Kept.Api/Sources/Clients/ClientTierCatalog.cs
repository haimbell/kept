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
        var tiers = await LoadAsync(db, ct);
        if (tiers.Count > 0)
        {
            return tiers;
        }

        var orgId = db.CurrentOrgId ?? throw new InvalidOperationException("No current org to seed client tiers for.");
        var seed = new List<ClientTier>();
        var position = 0;
        foreach (var (name, colour) in ClientTierColours.Defaults)
        {
            seed.Add(new ClientTier { Name = name, Colour = colour, Position = position++ });
        }

        foreach (var name in (await InUseAsync(db, ct)).Where(n => !seed.Any(t => Same(t.Name, n))).Order())
        {
            seed.Add(new ClientTier { Name = name, Colour = CustomColours[(position - 3) % CustomColours.Length], Position = position++ });
        }

        // The first requests of a new org often arrive together and all find none. ON CONFLICT lets every one of them
        // insert without a unique violation (which would also abort a surrounding transaction), and leaves the caller's
        // own pending changes unsaved; each then reads back whatever won.
        Guid[] ids = [.. seed.Select(t => t.Id)];
        string[] names = [.. seed.Select(t => t.Name)];
        string[] colours = [.. seed.Select(t => t.Colour)];
        int[] positions = [.. seed.Select(t => t.Position)];
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO client_tiers (id, org_id, name, colour, position)
            SELECT d.id, {orgId}, d.name, d.colour, d.position FROM unnest({ids}, {names}, {colours}, {positions}) AS d(id, name, colour, position)
            ON CONFLICT (org_id, name) DO NOTHING
            """, ct);
        return await LoadAsync(db, ct);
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

    private static Task<List<ClientTier>> LoadAsync(KeptDbContext db, CancellationToken ct) =>
        db.ClientTiers.OrderBy(t => t.Position).ThenBy(t => t.Name).ToListAsync(ct);

    public static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static async Task<List<string>> InUseAsync(KeptDbContext db, CancellationToken ct) =>
        (await db.ClientTierRules.AsNoTracking().Select(r => r.Tier).ToListAsync(ct))
            .Concat(await db.ResponsePolicies.AsNoTracking().Where(p => p.ClientTier != null).Select(p => p.ClientTier!).ToListAsync(ct))
            .Concat(await db.CrmRecords.AsNoTracking().Where(r => r.Tier != null).Select(r => r.Tier!).ToListAsync(ct))
            .Concat(await db.ClientTierAssignments.AsNoTracking().Select(a => a.Tier).ToListAsync(ct))
            .Select(n => n.Trim()).Where(n => n.Length is > 0 and <= 100)
            .DistinctBy(n => n.ToLowerInvariant()).ToList();
}
