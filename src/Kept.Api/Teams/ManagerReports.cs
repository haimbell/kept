using System.Text.Json;
using Kept.Core.Load;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

public sealed record DayLoadDto(DateOnly Date, int? Percent, int WorkMinutes, int AvailableMinutes, bool Off);

/// <summary>Load against the range. status: unknown, under, inRange or over; weeks: how many weeks running; flagged from two.</summary>
public sealed record LoadSummaryDto(int? Percent, int WorkMinutes, int AvailableMinutes, int ConstantMinutes, RangeDto? Range, LoadStatus Status, int Weeks, bool Flagged);

/// <summary>A task moved past its window, with the reason given. Slippage is visible to the manager in full.</summary>
public sealed record MovedDto(Guid UserId, string Person, Guid? TaskId, string Title, DateTimeOffset? From, DateTimeOffset? To, string? Reason, DateTimeOffset At);

public sealed record TierDto(string Tier, int Total, int WithinDeadline);

/// <summary>Client emails handled by the people in view: answered within the deadline out of all that were due.</summary>
public sealed record ClientEmailsDto(int Total, int WithinDeadline, IReadOnlyList<TierDto> Tiers);

/// <summary>The queries Team and Person share: moves past the window, silent slips and client email response.</summary>
public static class ManagerReports
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record SpanJson(DateTimeOffset Start, DateTimeOffset End);

    public static LoadSummaryDto Summary(PersonLoad load, RangeDto? range) => new(
        load.Current.Percent, load.Current.WorkMinutes, load.Current.AvailableMinutes, load.Current.ConstantMinutes, range,
        load.Standing.Status, load.Standing.Weeks, load.Standing.Flagged);

    public static DayLoadDto Day(DayLoad d) => new(d.Date, d.Percent, d.WorkMinutes, d.AvailableMinutes, d.Off);

    public static async Task<List<MovedDto>> MovedPastWindowAsync(KeptDbContext db, IReadOnlyList<Guid> userIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = await db.PlanEvents.AsNoTracking()
            .Where(e => e.Kind == PlanEventKind.MovedPastWindow && e.At >= from && e.At < to
                        && ((e.UserId != null && userIds.Contains(e.UserId.Value))
                            || (e.UserId == null && db.WorkItems.Any(i => i.Id == e.WorkItemId && i.OwnerId != null && userIds.Contains(i.OwnerId.Value)))))
            .OrderByDescending(e => e.At)
            .Take(200)
            .ToListAsync(ct);
        var taskIds = rows.Select(r => r.WorkItemId).OfType<Guid>().Distinct().ToList();
        var tasks = await db.WorkItems.AsNoTracking().Where(i => taskIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => new { Title = i.Private ? WorkItem.PrivateTitle : i.Title, i.OwnerId }, ct);
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return [.. rows.Select(e =>
        {
            var task = e.WorkItemId is { } id ? tasks.GetValueOrDefault(id) : null;
            var user = e.UserId ?? task?.OwnerId ?? Guid.Empty;
            return new MovedDto(user, people.GetValueOrDefault(user, ""), e.WorkItemId, task?.Title ?? "", First(e.Before), First(e.After), e.Reason, e.At);
        })];
    }

    private static DateTimeOffset? First(string? spans)
    {
        if (string.IsNullOrEmpty(spans))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<SpanJson>>(spans, Json)?.OrderBy(s => s.Start).FirstOrDefault()?.Start;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Commitments due in the range that passed undone with no move and no reason: the only real problem.</summary>
    public static async Task<Dictionary<Guid, int>> SilentSlipsAsync(KeptDbContext db, IReadOnlyList<Guid> userIds, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken ct)
    {
        var slips = await db.Commitments.AsNoTracking()
            .Where(c => userIds.Contains(c.CommittedById) && c.DueAt >= from && c.DueAt < to && c.DueAt < now
                        && (c.State == CommitmentState.Missed
                            || (c.State == CommitmentState.Open && db.WorkItems.Any(i => i.Id == c.WorkItemId && i.Status == WorkStatus.Open)))
                        && !db.PlanEvents.Any(e => e.WorkItemId == c.WorkItemId && e.ActorId != null && e.Reason != null && e.Reason != ""
                                                  && (e.Kind == PlanEventKind.MovedPastWindow || e.Kind == PlanEventKind.Missed || e.Kind == PlanEventKind.Moved)))
            .GroupBy(c => c.CommittedById)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return slips.ToDictionary(s => s.Key, s => s.Count);
    }

    /// <summary>Null when nobody in view had a client email due in the range.</summary>
    public static async Task<ClientEmailsDto?> ClientEmailsAsync(KeptDbContext db, IReadOnlyList<Guid> userIds, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.WorkItems.AsNoTracking()
            .Where(i => i.OwnerId != null && userIds.Contains(i.OwnerId.Value) && i.TriggerEventId != null)
            .Join(db.TriggerEvents.Where(t => (t.Source == TriggerSource.Mailbox || t.Source == TriggerSource.SharedInbox) && t.OccurredAt >= from && t.OccurredAt < to),
                i => i.TriggerEventId, t => t.Id, (i, t) => new { i.DeadlineAt, t.ResolvedAt, t.ClientTier })
            .ToListAsync(ct);
        // Count those answered, and those whose deadline already passed unanswered.
        var due = rows.Where(r => r.ResolvedAt is not null || (r.DeadlineAt is { } d && d < now)).ToList();
        if (due.Count == 0)
        {
            return null;
        }

        static bool Within(DateTimeOffset? resolved, DateTimeOffset? deadline) => resolved is { } r && (deadline is null || r <= deadline);
        return new ClientEmailsDto(
            due.Count,
            due.Count(r => Within(r.ResolvedAt, r.DeadlineAt)),
            [.. due.GroupBy(r => r.ClientTier ?? "").Where(g => g.Key != "").OrderBy(g => g.Key)
                .Select(g => new TierDto(g.Key, g.Count(), g.Count(r => Within(r.ResolvedAt, r.DeadlineAt))))]);
    }
}
