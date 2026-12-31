using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Tasks;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

/// <summary>Which time frame was missed: today, this week, or by a date (<see cref="DoesntFitDto.FrameEnd"/>).</summary>
public enum FrameKind
{
    Today = 0,
    ThisWeek = 1,
    By = 2,
}

/// <summary>"Dana is off until Monday, so "Test the signup page" can't be done this week. Plan it for Monday 09:00?"</summary>
/// <param name="AwayUntil">The first day they work again, when time off is the reason; what the time off is isn't said.</param>
/// <param name="TimeZone">The person's time zone: the days above are theirs.</param>
public sealed record DoesntFitDto(Guid Id, Guid TaskId, string Title, Guid PersonId, string Person, FrameKind Frame, DateTimeOffset FrameEnd,
    FrameMissReason Reason, DateOnly? AwayUntil, SpanDto? Suggested, string TimeZone, DateTimeOffset At);

public enum FrameAnswerStatus
{
    Ok = 0,
    NotFound = 1,
    NotAllowed = 2,

    /// <summary>No suggestion to take, a day that has passed, or nobody to give it to.</summary>
    Invalid = 3,
}

/// <param name="Placed">Where it is planned now; empty when it still has no time.</param>
/// <param name="StillDoesntFit">The date or the person chosen doesn't work either: the same question, anew.</param>
public sealed record FrameAnswer(FrameAnswerStatus Status, IReadOnlyList<SpanDto> Placed, DoesntFitDto? StillDoesntFit = null)
{
    public static FrameAnswer Of(FrameAnswerStatus status) => new(status, []);
}

/// <summary>
/// Tasks that don't fit the time frame they were given in: what whoever gave them sees, their three answers (plan it at
/// the suggested date, on another date, or give it to someone else), and the check that finds them when a calendar changes.
/// </summary>
public sealed class FrameMissService(KeptDbContext db, PlanningService planning, TimeProvider clock, ILogger<FrameMissService> log)
{
    private const int DaysAhead = 90;

    public async Task<List<DoesntFitDto>> ListAsync(Actor me, CancellationToken ct, Guid? taskId = null)
    {
        var rows = await AttentionItems.DoesntFit(db, me).AsNoTracking().Where(m => taskId == null || m.WorkItemId == taskId)
            .OrderByDescending(m => m.CreatedAt).Take(30)
            .Join(db.WorkItems, m => m.WorkItemId, i => i.Id, (m, i) => new { Miss = m, Item = i })
            .Join(db.Users, x => x.Miss.OwnerId, u => u.Id, (x, u) => new { x.Miss, x.Item, u.DisplayName, u.TimeZone })
            .ToListAsync(ct);
        return [.. rows.OrderByDescending(x => x.Miss.CreatedAt).Select(x => new DoesntFitDto(x.Miss.Id, x.Item.Id, x.Item.Title, x.Miss.OwnerId, x.DisplayName, KindOf(x.Item, x.Miss),
            x.Miss.FrameEnd, x.Miss.Reason, x.Miss.AwayUntil,
            x.Miss.SuggestedStart is { } s && x.Miss.SuggestedEnd is { } e ? new SpanDto(s, e) : null, x.TimeZone, x.Miss.CreatedAt))];
    }

    /// <summary>Without any date the frame was the horizon; the basis ends with the person's own promise, if they made one.</summary>
    private static FrameKind KindOf(WorkItem item, FrameMiss miss) =>
        item.TargetAt is not null || item.DeadlineAt is not null || !miss.Basis.EndsWith("|-", StringComparison.Ordinal) || item.Horizon == Horizon.WhenThereIsRoom ? FrameKind.By
        : item.Horizon == Horizon.Today ? FrameKind.Today : FrameKind.ThisWeek;

    /// <param name="date">Pick another date: the day, in the time zone of the person who does it.</param>
    /// <param name="personId">Give it to someone else: whom.</param>
    public async Task<FrameAnswer> AnswerAsync(Actor me, Guid missId, FrameMissAnswer answer, DateOnly? date, Guid? personId, CancellationToken ct)
    {
        var miss = await AttentionItems.DoesntFit(db, me).SingleOrDefaultAsync(m => m.Id == missId, ct);
        if (miss is null)
        {
            return FrameAnswer.Of(FrameAnswerStatus.NotFound);
        }

        var item = await db.WorkItems.SingleAsync(i => i.Id == miss.WorkItemId, ct);
        if (!me.CanEdit(item))
        {
            return FrameAnswer.Of(FrameAnswerStatus.NotAllowed);
        }

        var now = clock.GetUtcNow();
        var before = item.OwnerId!.Value;
        List<string> changed;
        DateOnly planned;
        if (answer == FrameMissAnswer.GiveTo)
        {
            if (personId is not { } next || next == before || !await db.Users.AnyAsync(u => u.Id == next && u.OrgId == me.OrgId, ct))
            {
                return FrameAnswer.Of(FrameAnswerStatus.Invalid);
            }

            // The time frame stays as it was given; the estimate of the person it leaves goes with them.
            item.OwnerId = next;
            item.ManagerEffortSeconds ??= item.EffortSeconds;
            item.EffortSeconds = null;
            changed = ["ownerId"];
            planned = LocalDate(TimeFrame.StartOf(item, now), await ZoneAsync(next, ct));
        }
        else
        {
            var zone = await ZoneAsync(before, ct);
            var suggested = answer == FrameMissAnswer.PlanThen;
            if (suggested && (miss.SuggestedStart is null || miss.SuggestedEnd is null))
            {
                return FrameAnswer.Of(FrameAnswerStatus.Invalid);
            }

            var first = suggested ? LocalDate(miss.SuggestedStart!.Value, zone) : date ?? default;
            var last = suggested ? LocalDate(miss.SuggestedEnd!.Value.AddTicks(-1), zone) : first;
            var today = LocalDate(now, zone);
            if (last < today || last > today.AddDays(DaysAhead))
            {
                return FrameAnswer.Of(FrameAnswerStatus.Invalid);
            }

            // From that day, and done by the end of its work.
            item.NotBefore = PlanningCalendar.At(first, TimeOnly.MinValue, zone);
            var by = await EndOfWorkAsync(before, last, ct);
            item.TargetAt = by;
            changed = ["notBefore", "targetAt"];
            if (item.DeadlineAt is { } deadline && deadline < by)
            {
                item.DeadlineAt = by;
                changed.Add("deadlineAt");
            }

            planned = first;
        }

        // What the person had promised was about the old date.
        foreach (var promise in await db.Commitments.Where(c => c.WorkItemId == item.Id && c.State == CommitmentState.Open).ToListAsync(ct))
        {
            promise.State = CommitmentState.Renegotiated;
            promise.ClosedAt = now;
        }

        item.UpdatedAt = now;
        miss.AnsweredAt = now;
        miss.Answer = answer;
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = me.OrgId, WorkItemId = item.Id, ActorId = me.Id, At = now, Changed = changed,
            Kind = answer == FrameMissAnswer.GiveTo ? PlanEventKind.Updated : PlanEventKind.Moved, Reason = "It didn't fit in time.",
        });
        await db.SaveChangesAsync(ct);

        if (item.OwnerId != before)
        {
            await planning.PlanAsync(before, LocalDate(now, await ZoneAsync(before, ct)), ReplanMode.Week, ct);
        }

        var outcome = await planning.PlanAsync(item.OwnerId!.Value, planned, ReplanMode.Week, ct);
        return new FrameAnswer(FrameAnswerStatus.Ok,
            [.. outcome.Plan.Blocks.Where(b => b.TaskId == item.Id && b.End > now).OrderBy(b => b.Start).Select(b => new SpanDto(b.Start, b.End))],
            (await ListAsync(me, ct, item.Id)).FirstOrDefault());
    }

    /// <summary>
    /// Run with the policy clock: plans the week of anyone whose given work has no place in the plan yet, or sits where
    /// their calendar is now taken (time off added later), so whoever gave it hears without anyone opening the plan.
    /// </summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var tasks = await TimeFrames.Given(db).AsNoTracking()
            .Where(i => (i.Horizon != Horizon.WhenThereIsRoom || i.TargetAt != null || i.DeadlineAt != null)
                && !db.FrameMisses.Any(m => m.WorkItemId == i.Id && m.OwnerId == i.OwnerId && m.AnsweredAt == null && m.ClearedAt == null))
            .Where(i =>
                (i.DependsOn.Count == 0 && !db.ScheduledBlocks.Any(b => b.WorkItemId == i.Id && b.UserId == i.OwnerId && b.End > now))
                || db.ScheduledBlocks.Any(b => b.WorkItemId == i.Id && b.UserId == i.OwnerId && b.Start > now && !b.Pinned
                    && db.CalendarEvents.Any(e => e.UserId == b.UserId && e.Kind != Kept.Core.Calendar.CalendarEventKind.Note && e.Start < b.End && e.End > b.Start)))
            .Select(i => new { i.Id, Owner = i.OwnerId!.Value }).ToListAsync(ct);
        foreach (var person in tasks.GroupBy(t => t.Owner))
        {
            try
            {
                var zone = await ZoneAsync(person.Key, ct);
                var weeks = new HashSet<DateOnly> { LocalDate(now, zone) };
                var inputs = await planning.LoadAsync(person.Key, weeks.Single(), ReplanMode.Week, ct);
                var ids = person.Select(t => t.Id).Where(inputs.Frames.ContainsKey).ToList();
                if (ids.Count == 0)
                {
                    continue; // under way, or late already: there is no frame left to miss
                }

                // Work that starts in a later week is judged there.
                weeks = [.. ids.Select(id => PlanningCalendar.WeekStart(LocalDate(TimeFrame.StartOf(inputs.Tasks[id], now), zone), inputs.WeekStart.DayOfWeek))];
                foreach (var week in weeks)
                {
                    await planning.PlanAsync(person.Key, week, ReplanMode.Week, ct);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(e, "Checking whether given work fits failed for {UserId}", person.Key);
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>The end of the person's working hours that day, or of the day itself when they don't work then.</summary>
    private async Task<DateTimeOffset> EndOfWorkAsync(Guid userId, DateOnly day, CancellationToken ct)
    {
        var week = await planning.LoadAsync(userId, day, ReplanMode.Week, ct);
        var bounds = week.Days.Single(d => d.Date == day);
        return week.Working.Where(w => w.Start >= bounds.Start && w.Start < bounds.End).Select(w => (DateTimeOffset?)w.End).Max() ?? bounds.End;
    }

    private async Task<TimeZoneInfo> ZoneAsync(Guid userId, CancellationToken ct) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).SingleAsync(ct), out var zone) ? zone : TimeZoneInfo.Utc;

    private static DateOnly LocalDate(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
}
