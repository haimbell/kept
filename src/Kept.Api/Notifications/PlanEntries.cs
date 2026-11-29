using Kept.Core.Calendar;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

/// <summary>
/// The person's plan as the morning message compares it: each open task with its next planned block (from the saved
/// plan), when it is due and where it came from, and their meetings for the next week. Also takes the snapshot.
/// </summary>
public sealed class PlanEntries(KeptDbContext db, TimeProvider clock)
{
    private const int MaxTasks = 400;

    public async Task<List<PlanEntry>> ReadAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var tasks = await db.WorkItems.AsNoTracking()
            .Where(w => w.OwnerId == userId && w.Status == WorkStatus.Open)
            .OrderBy(w => w.CreatedAt).Take(MaxTasks)
            .Select(w => new
            {
                w.Id,
                w.Title,
                Due = w.TargetAt ?? w.DeadlineAt,
                Next = db.ScheduledBlocks.Where(b => b.WorkItemId == w.Id && b.UserId == userId && b.End > now).Min(b => (DateTimeOffset?)b.Start),
                Intake = db.WorkItemSources.Where(s => s.WorkItemId == w.Id).OrderBy(s => s.AddedAt).Select(s => s.Provider).FirstOrDefault(),
                External = db.ExternalItems.Where(x => x.Id == w.ExternalItemId).Select(x => x.Provider).FirstOrDefault(),
                Trigger = db.TriggerEvents.Where(t => t.Id == w.TriggerEventId).Select(t => (TriggerSource?)t.Source).FirstOrDefault(),
                Recurring = w.RecurringWorkId != null,
                From = w.CreatedById == userId ? null : db.Users.Where(u => u.Id == w.CreatedById).Select(u => u.DisplayName).FirstOrDefault(),
            })
            .ToListAsync(ct);
        var until = now.AddDays(8);
        var meetings = await db.CalendarEvents.AsNoTracking()
            .Where(e => e.UserId == userId && e.Kind == CalendarEventKind.Meeting && !e.AllDay && e.End > now && e.Start < until)
            .OrderBy(e => e.Start).Take(MaxTasks)
            .Select(e => new { e.Id, e.Title, e.Start })
            .ToListAsync(ct);

        return
        [
            .. tasks.Select(t => new PlanEntry
            {
                Key = $"t:{t.Id}",
                Title = t.Title,
                Start = t.Next,
                Due = t.Due,
                Source = t.Intake ?? t.External ?? (t.Trigger is { } s ? TriggerSources.ChipKind(s) : null)
                    ?? (t.Recurring ? "recurring" : null) ?? (t.From is { } who ? $"person:{who}" : null),
            }),
            .. meetings.Select(m => new PlanEntry { Key = $"e:{m.Id}", Title = m.Title, Start = m.Start, Meeting = true }),
        ];
    }

    /// <summary>Remembers the plan as the person sees it now (opening Today, or their morning message).</summary>
    public async Task TakeSnapshotAsync(Guid userId, CancellationToken ct, List<PlanEntry>? entries = null)
    {
        var now = clock.GetUtcNow();
        entries ??= await ReadAsync(userId, now, ct);
        var snapshot = await db.PlanSnapshots.SingleOrDefaultAsync(s => s.UserId == userId, ct);
        if (snapshot is null)
        {
            db.PlanSnapshots.Add(new PlanSnapshot { UserId = userId, TakenAt = now, Entries = entries });
        }
        else
        {
            snapshot.TakenAt = now;
            snapshot.Entries = entries;
        }

        await db.SaveChangesAsync(ct);
    }
}
