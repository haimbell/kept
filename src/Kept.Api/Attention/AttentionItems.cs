using Kept.Api.Platform;
using Kept.Core.Alerts;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

/// <summary>
/// What is on someone's Needs attention list, shared by the badge and the list:
/// <list type="bullet">
/// <item>unassigned missions in the org they haven't set aside ("Not me");</item>
/// <item>tasks someone else gave them that they haven't accepted or declined;</item>
/// <item>routines a manager gave them, until they accept or decline them (once: each cycle's task then needs nothing);</item>
/// <item>their commitments that came due without being done, until they answer "when instead?";</item>
/// <item>tasks they gave someone that don't fit in time, until they choose another date or person;</item>
/// <item>for managers, their team's moves past the window, answered misses and "can't by then" replies from the last week, until seen.</item>
/// </list>
/// </summary>
internal static class AttentionItems
{
    public static readonly TimeSpan TeamLookback = TimeSpan.FromDays(7);

    public static IQueryable<WorkItem> Unassigned(KeptDbContext db, Actor me) => db.WorkItems
        .Where(i => i.OwnerId == null && i.Status == WorkStatus.Open
            && !db.AttentionDismissals.Any(d => d.UserId == me.Id && d.WorkItemId == i.Id));

    /// <summary>
    /// Given to me by someone else, or by a source that asks first (a meeting's action item), and not answered by me yet:
    /// no commitment of mine (Accept or Pick a time), and not a mission I claimed myself. Can't by then hands it back,
    /// and Not relevant drops it, so either takes it off the list too.
    /// </summary>
    public static IQueryable<WorkItem> ToAccept(KeptDbContext db, Actor me) => db.WorkItems
        .Where(i => i.OwnerId == me.Id && (i.CreatedById != me.Id || i.AwaitsAccept) && i.Status == WorkStatus.Open
            && !db.Commitments.Any(c => c.WorkItemId == i.Id && c.CommittedById == me.Id)
            && !db.PlanEvents.Any(e => e.WorkItemId == i.Id && e.Kind == PlanEventKind.Claimed && e.ActorId == me.Id));

    /// <summary>
    /// Waiting for my reply and not urgent: placed tentatively in my plan (time held, drawn dashed) and reminded about
    /// gently. Urgent work, with an Act now on it, interrupts as Act now instead and is placed firm at once.
    /// </summary>
    public static IQueryable<WorkItem> Tentative(KeptDbContext db, Actor me) => ToAccept(db, me)
        .Where(i => !db.Alerts.Any(a => a.WorkItemId == i.Id && a.UserId == me.Id && a.Level == AlertLevel.ActNow));

    /// <summary>
    /// Where tasks a source asked about came from, for "Fireflies · Weekly catch-up" where a person's name would be:
    /// the provider and the place it names (the meeting). Only tasks waiting on <see cref="WorkItem.AwaitsAccept"/>.
    /// </summary>
    public static async Task<Dictionary<Guid, string>> SourcesAsync(KeptDbContext db, IEnumerable<WorkItem> items, CancellationToken ct)
    {
        var ids = items.Where(i => i.AwaitsAccept).Select(i => i.Id).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await db.IncomingSignals.AsNoTracking().Where(s => s.WorkItemId != null && ids.Contains(s.WorkItemId.Value))
            .OrderBy(s => s.ReceivedAt).Select(s => new { Id = s.WorkItemId!.Value, s.Provider, s.Channel }).ToListAsync(ct);
        return rows.GroupBy(r => r.Id).ToDictionary(g => g.Key, g =>
        {
            var first = g.First();
            var provider = Kept.Core.Intake.IntakeRules.ProviderName(first.Provider);
            return first.Channel is { Length: > 0 } where ? $"{provider} · {where}" : provider;
        });
    }

    public static IQueryable<Routine> RoutinesToAccept(KeptDbContext db, Actor me) => db.Routines
        .Where(r => r.OwnerId == me.Id && r.CreatedById != me.Id && r.State == RoutineState.Proposed);

    /// <summary>The latest commitment per open task of mine, when it came due undone.</summary>
    public static IQueryable<Commitment> Missed(KeptDbContext db, Actor me, DateTimeOffset now) => db.Commitments
        .Where(c => c.CommittedById == me.Id
            && (c.State == CommitmentState.Missed || (c.State == CommitmentState.Open && c.DueAt < now))
            && !db.Commitments.Any(n => n.WorkItemId == c.WorkItemId && n.CreatedAt > c.CreatedAt)
            && db.WorkItems.Any(i => i.Id == c.WorkItemId && i.OwnerId == me.Id && i.Status == WorkStatus.Open));

    /// <summary>The people a manager manages (members of teams they manage), never themselves.</summary>
    public static IQueryable<Guid> Reports(KeptDbContext db, Actor me) => db.TeamMembers
        .Where(m => m.UserId != me.Id && db.Teams.Any(t => t.Id == m.TeamId && t.ManagerId == me.Id))
        .Select(m => m.UserId);

    /// <summary>Tasks I gave someone that can't be placed in their time frame, until I choose what happens (<see cref="FrameMiss"/>).</summary>
    public static IQueryable<FrameMiss> DoesntFit(KeptDbContext db, Actor me) => db.FrameMisses
        .Where(m => m.UserId == me.Id && m.AnsweredAt == null && m.ClearedAt == null
            && db.WorkItems.Any(i => i.Id == m.WorkItemId && i.OwnerId == m.OwnerId && i.Status == WorkStatus.Open && !i.Private));

    public static IQueryable<PlanEvent> Team(KeptDbContext db, Actor me, DateTimeOffset now)
    {
        if (!me.IsManager)
        {
            return db.PlanEvents.Where(_ => false);
        }

        var since = now - TeamLookback;
        var reports = Reports(db, me);
        return db.PlanEvents.Where(e => e.At >= since && e.WorkItemId != null && e.UserId != null && reports.Contains(e.UserId.Value)
            && (e.Kind == PlanEventKind.MovedPastWindow || e.Kind == PlanEventKind.CantByThen || (e.Kind == PlanEventKind.Missed && e.ActorId == e.UserId))
            && !db.AttentionDismissals.Any(d => d.UserId == me.Id && d.PlanEventId == e.Id));
    }
}
