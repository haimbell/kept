using Kept.Api.Platform;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <summary>A source chip: where a task came from, with its deep link. Account: the person's label of the account it came through, when they have several.</summary>
public sealed record SourceChipDto(string Provider, string? Title, string? Url, bool External = true, string? Account = null);

/// <summary>The work intake created or linked, when the person may see it (their own, or an unassigned mission).</summary>
/// <param name="PlannedAt">When its next planned block starts (now or later), for "planned at 11:30"; null when not planned.</param>
public sealed record IncomingWorkDto(Guid Id, string Title, WorkStatus Status, Guid? OwnerId, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, bool FromPolicy,
    DateTimeOffset? PlannedAt = null);

/// <summary>
/// One incoming signal and what intake did with it. Title, snippet, actor and channel come from outside (External):
/// show them as data. <c>AssignedElsewhere</c>: a policy gave the work to someone else (its details are theirs).
/// </summary>
public sealed record IncomingItemDto(
    Guid Id,
    string Provider,
    SignalKind Kind,
    string Title,
    string? Snippet,
    string? Url,
    string? ActorName,
    string? Channel,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? DueAt,
    SignalUrgency Urgency,
    bool ResolvedInSource,
    IntakeOutcome Outcome,
    IntakeDecider DecidedBy,
    string? Reason,
    int? EffortMinutes,
    int? MinBlockMinutes,
    string? Context,
    IncomingWorkDto? Work,
    bool AssignedElsewhere,
    IReadOnlyList<SourceChipDto> Sources,
    bool SuggestDone,
    IntakeFeedback Feedback,
    bool External = true);

public sealed record IncomingPageDto(IReadOnlyList<IncomingItemDto> Items, int Page, int PageSize, bool HasMore);

/// <summary>
/// Who sees which signals. A signal for a person is theirs alone: no manager or admin sees it. A team-wide signal (a
/// shared inbox, a webhook) is seen by the owner of its work, by everyone while it is an unassigned mission, and by admins.
/// </summary>
public sealed class IncomingQueries(KeptDbContext db, TimeProvider clock)
{
    public IQueryable<IncomingSignal> Visible(Actor me) =>
        db.IncomingSignals.Where(s => s.UserId == me.Id
            || (s.UserId == null && (me.IsAdmin || db.WorkItems.Any(w => w.Id == s.WorkItemId && (w.OwnerId == me.Id || w.OwnerId == null)))));

    public async Task<IncomingSignal?> FindAsync(Actor me, Guid id, CancellationToken ct) =>
        await Visible(me).SingleOrDefaultAsync(s => s.Id == id, ct);

    public async Task<List<IncomingItemDto>> DtosAsync(Actor me, IReadOnlyList<IncomingSignal> rows, CancellationToken ct)
    {
        var workIds = rows.Where(r => r.WorkItemId != null).Select(r => r.WorkItemId!.Value).Distinct().ToList();
        var work = await db.WorkItems.AsNoTracking().Where(w => workIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);
        var sources = await SourcesAsync(workIds, ct);
        var labels = await Kept.Api.Sources.ConnectionPrivacy.LabelsAsync(db, [.. rows.Where(r => r.ConnectionId != null).Select(r => r.ConnectionId!.Value).Distinct()], ct);
        var now = clock.GetUtcNow();
        var planned = (await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId != null && workIds.Contains(b.WorkItemId.Value) && b.End > now)
                .GroupBy(b => b.WorkItemId!.Value).Select(g => new { Id = g.Key, Start = g.Min(b => b.Start) }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => x.Start);
        return [.. rows.Select(r =>
        {
            var item = r.WorkItemId is { } id ? work.GetValueOrDefault(id) : null;
            var mine = item is not null && (item.OwnerId == me.Id || item.OwnerId == null);
            return new IncomingItemDto(
                r.Id, r.Provider, r.Kind, r.Title, r.Snippet, r.Url, r.ActorName, r.Channel, r.OccurredAt, r.ReceivedAt, r.DueAt, r.Urgency,
                r.ResolvedInSource, r.Outcome, r.DecidedBy, r.Reason, r.EffortMinutes, r.MinBlockMinutes, r.Context,
                mine ? new IncomingWorkDto(item!.Id, item.Title, item.Status, item.OwnerId, item.TargetAt, item.DeadlineAt, item.TriggerEventId is not null,
                    planned.TryGetValue(item.Id, out var at) ? at : null) : null,
                item is not null && !mine,
                mine ? sources.GetValueOrDefault(item!.Id, []) : Chip(r, labels),
                r.SuggestDone && mine && item!.Status == WorkStatus.Open,
                r.Feedback);
        })];
    }

    /// <summary>Each task's source chips, one per provider item, oldest first.</summary>
    public async Task<Dictionary<Guid, List<SourceChipDto>>> SourcesAsync(IReadOnlyCollection<Guid> workItemIds, CancellationToken ct)
    {
        var rows = await db.WorkItemSources.AsNoTracking().Where(s => workItemIds.Contains(s.WorkItemId)).OrderBy(s => s.AddedAt)
            .Select(s => new { s.WorkItemId, s.Provider, s.Title, s.Url, ConnectionId = db.IncomingSignals.Where(x => x.Id == s.SignalId).Select(x => x.ConnectionId).FirstOrDefault() })
            .ToListAsync(ct);
        var labels = await Kept.Api.Sources.ConnectionPrivacy.LabelsAsync(db, [.. rows.Where(r => r.ConnectionId != null).Select(r => r.ConnectionId!.Value).Distinct()], ct);
        return rows.GroupBy(s => s.WorkItemId).ToDictionary(g => g.Key, g => g.Select(s => new SourceChipDto(s.Provider, s.Title, s.Url,
            Account: s.ConnectionId is { } c ? labels.GetValueOrDefault(c) : null)).ToList());
    }

    private static List<SourceChipDto> Chip(IncomingSignal r, Dictionary<Guid, string> labels) =>
        [new SourceChipDto(r.Provider, r.Title, r.Url, Account: r.ConnectionId is { } c ? labels.GetValueOrDefault(c) : null)];

    /// <summary>The start of the person's day, in UTC.</summary>
    public static DateTimeOffset StartOfToday(Actor me, TimeProvider clock) =>
        Core.Scheduling.PlanningCalendar.At(me.Today(clock), TimeOnly.MinValue, me.TimeZone);
}
