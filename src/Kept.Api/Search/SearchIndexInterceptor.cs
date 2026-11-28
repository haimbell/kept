using Kept.Core.Integrations;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Search;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kept.Api.Search;

/// <summary>
/// Keeps <see cref="SearchDocument"/> in sync with the rows it indexes, inside the same SaveChanges (so in the same
/// transaction): tasks, goals, response policies, people, linked external items, and plan history written by a person
/// with a reason. Constants are never indexed. Bulk ExecuteUpdate/ExecuteDelete bypass this, so code that changes
/// indexed text in bulk must call <see cref="SearchIndexer.ReindexAsync"/>.
/// </summary>
public sealed class SearchIndexInterceptor : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is KeptDbContext db)
        {
            await SyncAsync(db, cancellationToken);
        }

        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is KeptDbContext db)
        {
            SyncAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        }

        return result;
    }

    internal sealed record Change(SearchEntity Type, Guid Id, Guid OrgId, (string Title, string Body)? Text);

    /// <summary>The index entry for a row, or null when the row isn't indexed. Plan events are handled by the caller.</summary>
    internal static Change? Describe(object entity, bool gone) => entity switch
    {
        WorkItem w => new(SearchEntity.Task, w.Id, w.OrgId, gone ? null : (w.Title, SearchText.Join(w.Notes, string.Join(' ', w.Tags)))),
        Goal g => new(SearchEntity.Goal, g.Id, g.OrgId, gone ? null : (g.Title, SearchText.Join(g.Notes, string.Join(' ', g.Tags)))),
        ResponsePolicy p => new(SearchEntity.Policy, p.Id, p.OrgId, gone ? null : (p.Name, SearchText.Join(p.Source.ToString(), p.ClientTier))),
        ExternalItem x => new(SearchEntity.ExternalItem, x.Id, x.OrgId, gone ? null : (SearchText.Join(x.ExternalId, x.Title), SearchText.Join(x.Provider, x.State))),
        KeptUser u when u.OrgId != Guid.Empty => new(SearchEntity.Person, u.Id, u.OrgId, gone ? null : (u.DisplayName, SearchText.Join(u.Email, u.JobRole))),
        _ => null,
    };

    private static async Task SyncAsync(KeptDbContext db, CancellationToken ct)
    {
        db.ChangeTracker.DetectChanges();
        var changes = new List<Change>();
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var gone = entry.State == EntityState.Deleted;
            if (Describe(entry.Entity, gone) is { } described)
            {
                changes.Add(described);
                continue;
            }

            switch (entry.Entity)
            {
                case PlanEvent e when e.ActorId is not null && e.WorkItemId is { } taskId && !string.IsNullOrWhiteSpace(e.Reason) && entry.State == EntityState.Added:
                    var title = db.ChangeTracker.Entries<WorkItem>().FirstOrDefault(t => t.Entity.Id == taskId)?.Entity.Title
                                ?? await db.WorkItems.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                                    .Where(t => t.Id == taskId && t.OrgId == e.OrgId).Select(t => t.Title).FirstOrDefaultAsync(ct);
                    if (title is not null)
                    {
                        changes.Add(new(SearchEntity.PlanEvent, e.Id, e.OrgId, (title, e.Reason)));
                    }

                    break;
            }
        }

        await ApplyAsync(db, changes, ct);
    }

    internal static async Task ApplyAsync(KeptDbContext db, List<Change> changes, CancellationToken ct)
    {
        if (changes.Count == 0)
        {
            return;
        }

        var ids = changes.Select(c => c.Id).Distinct().ToList();
        var existing = await db.SearchDocuments.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(d => ids.Contains(d.EntityId)).ToListAsync(ct);
        foreach (var change in changes)
        {
            var doc = existing.FirstOrDefault(d => d.EntityId == change.Id && d.EntityType == change.Type && d.OrgId == change.OrgId);
            if (change.Text is not { } text)
            {
                if (doc is not null)
                {
                    db.SearchDocuments.Remove(doc);
                }

                continue;
            }

            var title = SearchText.Clip(text.Title, 1000);
            var body = SearchText.Clip(text.Body, 20_000);
            var terms = SearchText.Clip(SearchText.Terms(title + " " + body), 20_000);
            if (doc is null)
            {
                doc = new SearchDocument
                {
                    OrgId = change.OrgId, EntityType = change.Type, EntityId = change.Id,
                    Language = SearchText.Language(title + " " + body), Title = title, Body = body, Terms = terms,
                };
                existing.Add(doc);
                db.SearchDocuments.Add(doc);
            }
            else if (doc.Title != title || doc.Body != body)
            {
                doc.Title = title;
                doc.Body = body;
                doc.Terms = terms;
                doc.Language = SearchText.Language(title + " " + body);
                doc.EmbeddingStale = true;
                doc.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
    }
}
