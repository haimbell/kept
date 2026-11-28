using Kept.Core.Planning;
using Kept.Core.Search;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Search;

/// <summary>Rebuilds the current org's search index from its rows (after an upgrade, or bulk changes that bypass SaveChanges).</summary>
public sealed class SearchIndexer(KeptDbContext db)
{
    public async Task<int> ReindexAsync(CancellationToken ct = default)
    {
        var changes = new List<SearchIndexInterceptor.Change>();
        void Add(IEnumerable<object> rows) => changes.AddRange(rows.Select(r => SearchIndexInterceptor.Describe(r, gone: false)).OfType<SearchIndexInterceptor.Change>());

        Add(await db.WorkItems.AsNoTracking().ToListAsync(ct));
        Add(await db.Goals.AsNoTracking().ToListAsync(ct));
        Add(await db.ResponsePolicies.AsNoTracking().ToListAsync(ct));
        Add(await db.ExternalItems.AsNoTracking().ToListAsync(ct));
        Add(await db.Users.AsNoTracking().Where(u => u.OrgId == db.CurrentOrgId).ToListAsync(ct));
        var history = await db.PlanEvents.AsNoTracking()
            .Where(e => e.ActorId != null && e.WorkItemId != null && e.Reason != null && e.Reason != "")
            .Join(db.WorkItems, e => e.WorkItemId, w => w.Id, (e, w) => new { e.Id, e.OrgId, w.Title, e.Reason })
            .ToListAsync(ct);
        changes.AddRange(history.Select(h => new SearchIndexInterceptor.Change(SearchEntity.PlanEvent, h.Id, h.OrgId, (h.Title, h.Reason!))));

        await SearchIndexInterceptor.ApplyAsync(db, changes, ct);
        await db.SaveChangesAsync(ct);
        return changes.Count;
    }
}
