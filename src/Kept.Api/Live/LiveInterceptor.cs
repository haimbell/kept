using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kept.Api.Live;

/// <summary>
/// Tells open pages when a SaveChanges touched something they show (<see cref="LiveTopics.Of"/>), once it is committed:
/// right after the save, or, inside a transaction, when that commits (a rollback drops it). Bulk ExecuteUpdate/ExecuteDelete
/// bypass this, so code that changes shown rows in bulk calls <see cref="ILiveNotifier.Changed"/> itself.
/// </summary>
public sealed class LiveInterceptor(ILiveNotifier notifier) : SaveChangesInterceptor, IDbTransactionInterceptor
{
    /// <summary>The people a row belongs to: whichever of these it has, before and after the save (a reassigned task
    /// is news to both owners).</summary>
    private static readonly string[] PersonProperties = ["UserId", "OwnerId", "AssigneeId", "CreatedById", "ActorId"];

    /// <summary>Saved, not yet committed: per context, so two requests never mix.</summary>
    private readonly ConditionalWeakTable<DbContext, List<LiveChange>> _pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        AfterSave(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        AfterSave(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Drop(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Drop(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Publish(eventData.Context);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Publish(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Forget(eventData.Context);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    /// <summary>What this save changes, from the change tracker (before saving, while deleted rows still have their values).</summary>
    internal static IEnumerable<LiveChange> Describe(IEnumerable<EntityEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) || LiveTopics.Of(entry.Entity) is not { } topic)
            {
                continue;
            }

            if (entry.Metadata.FindProperty("OrgId") is null || entry.CurrentValues["OrgId"] is not Guid org || org == Guid.Empty)
            {
                continue;
            }

            var people = new HashSet<Guid>();
            foreach (var name in PersonProperties)
            {
                if (entry.Metadata.FindProperty(name) is null)
                {
                    continue;
                }

                if (entry.CurrentValues[name] is Guid now && now != Guid.Empty) people.Add(now);
                if (entry.State == EntityState.Modified && entry.OriginalValues[name] is Guid before && before != Guid.Empty) people.Add(before);
            }

            // A row with no person on it (a team mission, a commitment, a shared connection) is anyone's news.
            yield return new LiveChange(org, [topic], people.Count == 0 ? null : [.. people]);
        }
    }

    private void Collect(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        var changes = Describe(context.ChangeTracker.Entries()).ToList();
        if (changes.Count > 0)
        {
            _pending.GetOrCreateValue(context).AddRange(changes);
        }
    }

    private void AfterSave(DbContext? context)
    {
        if (context is not null && context.Database.CurrentTransaction is null)
        {
            Publish(context);
        }
    }

    private void Publish(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var changes))
        {
            return;
        }

        _pending.Remove(context);
        // One action's rows: when some name people (the task's owner), the rows without one (its plan history, its
        // commitment) are about them too, not news to the whole org.
        var named = changes.Where(c => c.Users is not null).Select(c => c.OrgId).ToHashSet();
        foreach (var change in LiveChange.Merge(changes.Select(c => c.Users is null && named.Contains(c.OrgId) ? c with { Users = [] } : c)))
        {
            notifier.Changed(change);
        }
    }

    private void Drop(DbContext? context)
    {
        // A failed save inside a transaction may still be followed by a commit of what saved before it; keep those.
        if (context is not null && context.Database.CurrentTransaction is null)
        {
            Forget(context);
        }
    }

    private void Forget(DbContext? context)
    {
        if (context is not null)
        {
            _pending.Remove(context);
        }
    }
}
