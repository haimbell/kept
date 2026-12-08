using System.Text.Json;
using Kept.Api.Planning;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

public sealed record PolicyRefDto(Guid Id, string Name, int TargetMinutes, int DeadlineMinutes);

public sealed record TriggerRefDto(TriggerSource Source, string? Summary, string? Url, string? ClientTier, DateTimeOffset OccurredAt, DateTimeOffset DetectedAt);

/// <summary>The capacity check for one piece of work on the signed-in person's week. Titles of moved work are their own.</summary>
public sealed record FitSummaryDto(bool Fits, IReadOnlyList<SpanDto> Placement, int MissingMinutes, RiskKind? Risk, IReadOnlyList<FitMoveSummaryDto> Moves);

public sealed record FitMoveSummaryDto(Guid? TaskId, string? Title, MoveKind Kind, IReadOnlyList<SpanDto> Before, IReadOnlyList<SpanDto> After);

/// <summary>Helpers the member endpoints share: the dry run for an existing task, replanning after a change, spans as JSON.</summary>
internal static class MemberWork
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? Spans(IEnumerable<SpanDto> spans)
    {
        var list = spans.Select(s => new { start = s.Start, end = s.End }).ToList();
        return list.Count == 0 ? null : JsonSerializer.Serialize(list, Json);
    }

    public static List<SpanDto> ParseSpans(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<SpanDto>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The task as the scheduler would see it, as a candidate for <c>userId</c>'s week.</summary>
    public static SchedTask Candidate(WorkItem t, DateTimeOffset now, int? effortSeconds = null) => new()
    {
        Id = t.Id,
        TimeClass = t.TimeClass == TimeClass.DeadlineBound || (t.TargetAt ?? t.DeadlineAt) is not null ? TimeClass.DeadlineBound : TimeClass.Flexible,
        RemainingMinutes = (int)Math.Ceiling((effortSeconds ?? t.EffectiveEffortSeconds) / 60.0),
        MinBlockMinutes = t.MinBlockMinutes,
        Splittable = t.Splittable,
        ContextId = t.ContextId,
        Horizon = t.Horizon,
        Rank = t.Rank,
        TargetAt = t.TargetAt,
        DeadlineAt = t.DeadlineAt,
        NotBefore = t.NotBefore,
        CreatedAt = now,
    };

    /// <summary>Its window is over: the deadline (or, without one, the target) has passed.</summary>
    public static bool WindowPassed(WorkItem t, DateTimeOffset now) => (t.DeadlineAt ?? t.TargetAt) is { } end && end <= now;

    /// <summary>
    /// The task as someone taking it on would place it: in its window, or, once that has passed, at the first free time
    /// from now (no time before the deadline is left, so looking there would never find room).
    /// </summary>
    public static SchedTask ClaimCandidate(WorkItem t, DateTimeOffset now) => WindowPassed(t, now)
        ? Candidate(t, now) with { TimeClass = TimeClass.Flexible, TargetAt = null, DeadlineAt = null, Horizon = Horizon.Today }
        : Candidate(t, now);

    /// <summary>Room in the window: placed in full and not past the deadline (past the target is still in the window).</summary>
    public static bool HasRoom(FitResult fit) =>
        fit.MissingMinutes == 0 && fit.Placement.Count > 0 && fit.Risk?.Kind is not (RiskKind.PastDeadline or RiskKind.NotPlaced);

    public static async Task<FitSummaryDto> FitAsync(PlanningService planning, Guid userId, DateOnly date, SchedTask candidate, CancellationToken ct)
    {
        var (inputs, fit) = await planning.FitAsync(userId, date, candidate, ct);
        static List<SpanDto> S(IEnumerable<Interval> i) => [.. i.Select(x => new SpanDto(x.Start, x.End))];
        return new FitSummaryDto(HasRoom(fit), S(fit.Placement), fit.MissingMinutes, fit.Risk?.Kind,
            [.. fit.Moves.Where(m => m.Kind != MoveKind.Added).Select(m => new FitMoveSummaryDto(m.TaskId,
                m.TaskId is { } id && inputs.Tasks.TryGetValue(id, out var task) ? task.Title
                : m.RecurringId is { } r && inputs.Recurring.TryGetValue(r, out var rec) ? rec.Title : null,
                m.Kind, S(m.Before), S(m.After)))]);
    }

    /// <summary>Brings the person's plan up to date after a change, for the week of each date given.</summary>
    public static async Task ReplanAsync(PlanningService planning, Guid userId, CancellationToken ct, params DateOnly[] dates)
    {
        var first = await planning.FirstDayAsync(userId, ct);
        foreach (var week in dates.Select(d => PlanningCalendar.WeekStart(d, first)).Distinct())
        {
            await planning.PlanAsync(userId, week, ReplanMode.Week, ct);
        }
    }

    public static DateOnly LocalDate(DateTimeOffset instant, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

    public static async Task<(Dictionary<Guid, TriggerEvent> Triggers, Dictionary<Guid, ResponsePolicy> Policies)> PoliciesAsync(KeptDbContext db, IEnumerable<WorkItem> items, CancellationToken ct)
    {
        var triggerIds = items.Where(i => i.TriggerEventId != null).Select(i => i.TriggerEventId!.Value).Distinct().ToList();
        var triggers = await db.TriggerEvents.AsNoTracking().Where(t => triggerIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var policyIds = triggers.Values.Where(t => t.PolicyId != null).Select(t => t.PolicyId!.Value).Distinct().ToList();
        var policies = await db.ResponsePolicies.AsNoTracking().Where(p => policyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        return (triggers, policies);
    }

    public static PolicyRefDto? Policy(WorkItem item, Dictionary<Guid, TriggerEvent> triggers, Dictionary<Guid, ResponsePolicy> policies) =>
        item.TriggerEventId is { } t && triggers.TryGetValue(t, out var trigger) && trigger.PolicyId is { } p && policies.TryGetValue(p, out var policy)
            ? new PolicyRefDto(policy.Id, policy.Name, policy.TargetMinutes, policy.DeadlineMinutes)
            : null;

    public static TriggerRefDto? Trigger(WorkItem item, Dictionary<Guid, TriggerEvent> triggers) =>
        item.TriggerEventId is { } t && triggers.TryGetValue(t, out var e) ? new TriggerRefDto(e.Source, e.Summary, e.Url, e.ClientTier, e.OccurredAt, e.DetectedAt) : null;
}
