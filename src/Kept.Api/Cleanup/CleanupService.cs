using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Sources;
using Kept.Api.Sources.Twenty;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Cleanup;

public sealed record CleanupSourceDto(string Provider, string? Title, string? Url)
{
    public bool External => true;
}

public sealed record CleanupTaskDto(Guid Id, string Title, DateTimeOffset DeadlineAt, CleanupSourceDto? Source);

public sealed record CleanupClosedDto(Guid Id, string Title, CleanupSourceDto? Source);

public sealed record CleanupDto(string TimeZone, IReadOnlyList<CleanupTaskDto> Tasks, IReadOnlyList<CleanupClosedDto> Closed, IReadOnlyList<DateOnly> Days);

/// <param name="Answer">done, stillOn, waiting or notRelevant.</param>
/// <param name="Day">stillOn: the new day. waiting: the day to check back.</param>
public sealed record CleanupPick(Guid TaskId, string Answer, DateOnly? Day = null);

public sealed record CleanupRequest(IReadOnlyList<CleanupPick>? Answers);

public sealed record CleanupResultDto(int Done, int Moved, int Waiting, int Dropped, int Skipped);

/// <summary>
/// The morning cleanup: the person's open tasks past their deadline (before the start of their today), settled one pick
/// each. Ticket tasks ask Twenty first: solved or closed there, Kept closes the task itself; someone else's move (pending,
/// on hold, with the developers), it waits until the ticket is on us again. Only what Kept can't settle is asked.
/// Anything unanswered stays as it is and is asked again the next morning.
/// </summary>
public sealed class CleanupService(KeptDbContext db, PlanningService planning, ITwentyClient twenty, ISecretProtector protector, TimeProvider clock,
    ILogger<CleanupService> log)
{
    /// <summary>On a task Kept closed because its source already had it settled.</summary>
    public const string SettledInSource = "settledInSource";

    /// <summary>On what the person settled in the cleanup.</summary>
    public const string ReasonCode = "cleanup";

    /// <summary>The working days offered for "Still on it" and "Waiting on someone".</summary>
    public const int DaysOffered = 5;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(8);

    /// <summary>The start of the person's today: deadlines before it are past.</summary>
    public static DateTimeOffset StartOfToday(Actor me, TimeProvider clock) => PlanningCalendar.At(me.Today(clock), TimeOnly.MinValue, me.TimeZone);

    /// <summary>The person's open tasks past their deadline, oldest deadline first. Work still waiting for their Accept is asked about elsewhere.</summary>
    public IQueryable<WorkItem> PastDeadline(Guid userId, DateTimeOffset startOfToday) =>
        db.WorkItems.Where(i => i.OwnerId == userId && i.Status == WorkStatus.Open && !i.AwaitsAccept && i.DeadlineAt != null && i.DeadlineAt < startOfToday);

    public async Task<CleanupDto> ReadAsync(Actor me, CancellationToken ct)
    {
        await SettleTicketsAsync(me.Id, StartOfToday(me, clock), ct);
        var start = StartOfToday(me, clock);
        var tasks = await PastDeadline(me.Id, start).AsNoTracking().OrderBy(i => i.DeadlineAt).ThenBy(i => i.Id)
            .Select(i => new { i.Id, i.Title, DeadlineAt = i.DeadlineAt!.Value }).ToListAsync(ct);
        var closed = await db.PlanEvents.AsNoTracking()
            .Where(e => e.UserId == me.Id && e.Kind == PlanEventKind.Completed && e.ReasonCode == SettledInSource && e.At >= start && e.WorkItemId != null)
            .Join(db.WorkItems.Where(i => i.Status == WorkStatus.Done), e => e.WorkItemId, i => i.Id, (e, i) => new { i.Id, i.Title })
            .Distinct().ToListAsync(ct);
        var sources = await SourcesAsync([.. tasks.Select(t => t.Id), .. closed.Select(c => c.Id)], ct);
        return new CleanupDto(
            me.TimeZoneId,
            [.. tasks.Select(t => new CleanupTaskDto(t.Id, t.Title, t.DeadlineAt, sources.GetValueOrDefault(t.Id)))],
            [.. closed.Select(c => new CleanupClosedDto(c.Id, c.Title, sources.GetValueOrDefault(c.Id)))],
            await WorkingDaysAsync(me, ct));
    }

    /// <summary>Applies the picks, then rebuilds the plan once. Unanswered tasks are left as they are.</summary>
    public async Task<TaskActionResult<CleanupResultDto>> ApplyAsync(Actor me, IReadOnlyList<CleanupPick> picks, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = me.Today(clock);
        var errors = new Dictionary<string, string[]>();
        foreach (var (pick, i) in picks.Select((p, i) => (p, i)))
        {
            if (pick.Answer is not ("done" or "stillOn" or "waiting" or "notRelevant"))
            {
                errors[$"answers[{i}].answer"] = ["Pick done, stillOn, waiting or notRelevant."];
            }
            else if (pick.Answer is "stillOn" or "waiting" && (pick.Day is not { } day || day <= today || day > today.AddDays(60)))
            {
                errors[$"answers[{i}].day"] = ["Pick a day from tomorrow up to 60 days ahead."];
            }
        }

        if (picks.Select(p => p.TaskId).Distinct().Count() != picks.Count)
        {
            errors["answers"] = ["One answer per task."];
        }

        if (errors.Count > 0)
        {
            return new(TaskActionStatus.Invalid, Errors: errors);
        }

        var asked = await PastDeadline(me.Id, StartOfToday(me, clock)).CountAsync(ct);
        var ids = picks.Select(p => p.TaskId).ToList();
        var items = await db.WorkItems.Where(i => ids.Contains(i.Id) && i.OwnerId == me.Id && i.Status == WorkStatus.Open).ToDictionaryAsync(i => i.Id, ct);
        var periods = await PeriodsAsync(me.Id, ct);
        int done = 0, moved = 0, waiting = 0, dropped = 0;
        foreach (var pick in picks)
        {
            // Settled meanwhile (done from its card, or by Twenty): nothing left to answer.
            if (!items.TryGetValue(pick.TaskId, out var item))
            {
                continue;
            }

            switch (pick.Answer)
            {
                case "done":
                    await TaskActions.DoneAsync(me, item.Id, db, planning, clock, ct, replan: false);
                    done++;
                    break;
                case "stillOn":
                    // The new day is its deadline: by the end of that working day, so it isn't past it tomorrow.
                    var before = item.DeadlineAt;
                    item.DeadlineAt = EndOfDay(pick.Day!.Value, periods, me.TimeZone);
                    if (item.TargetAt > item.DeadlineAt) item.TargetAt = null;
                    item.UpdatedAt = now;
                    db.PlanEvents.Add(new PlanEvent
                    {
                        OrgId = me.OrgId, WorkItemId = item.Id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Updated, Changed = ["deadlineAt"],
                        ReasonCode = ReasonCode, Reason = $"Deadline {before:O} → {item.DeadlineAt:O}", At = now,
                    });
                    moved++;
                    break;
                case "waiting":
                    await StopClockAsync(item.Id, now, ct);
                    item.Status = WorkStatus.Waiting;
                    item.WaitingUntil = PlanningCalendar.At(pick.Day!.Value, StartTime(pick.Day.Value, periods), me.TimeZone);
                    item.DeadlineAt = EndOfDay(pick.Day.Value, periods, me.TimeZone);
                    if (item.TargetAt > item.DeadlineAt) item.TargetAt = null;
                    item.UpdatedAt = now;
                    db.PlanEvents.Add(new PlanEvent
                    {
                        OrgId = me.OrgId, WorkItemId = item.Id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Waiting,
                        ReasonCode = MoveReasons.WaitingOnSomeone, At = now,
                    });
                    waiting++;
                    break;
                default:
                    await StopClockAsync(item.Id, now, ct);
                    item.Status = WorkStatus.Dropped;
                    item.CompletedAt = null;
                    item.UpdatedAt = now;
                    db.PlanEvents.Add(new PlanEvent
                    {
                        OrgId = me.OrgId, WorkItemId = item.Id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Dropped,
                        ReasonCode = ReasonCode, Reason = "Not relevant", At = now,
                    });
                    dropped++;
                    break;
            }
        }

        await db.SaveChangesAsync(ct);
        await MemberWork.ReplanAsync(planning, me.Id, ct, today);
        var settled = done + moved + waiting + dropped;
        return new(TaskActionStatus.Ok, new CleanupResultDto(done, moved, waiting, dropped, Math.Max(0, asked - settled)));
    }

    /// <summary>
    /// Asks Twenty about the person's ticket tasks past their deadline, and the ones waiting on their ticket. Solved or
    /// closed: done. Someone else's move: waiting. On us again: open, unless a newer task already carries the ticket on.
    /// A ticket Kept can't read is left for the person to answer.
    /// </summary>
    public async Task SettleTicketsAsync(Guid userId, DateTimeOffset startOfToday, CancellationToken ct)
    {
        var candidates = await db.WorkItems
            .Where(i => i.OwnerId == userId && ((i.Status == WorkStatus.Open && !i.AwaitsAccept && i.DeadlineAt < startOfToday) || (i.Status == WorkStatus.Waiting && i.WaitingUntil == null)))
            .Join(db.WorkItemSources.Where(s => s.Provider == Providers.Twenty && s.ExternalId.StartsWith(TwentyTickets.IdPrefix)), i => i.Id, s => s.WorkItemId,
                (i, s) => new { Item = i, s.ExternalId, s.SignalId })
            .ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return;
        }

        var signalIds = candidates.Where(c => c.SignalId != null).Select(c => c.SignalId!.Value).ToList();
        var connectionOf = await db.IncomingSignals.AsNoTracking().Where(s => signalIds.Contains(s.Id) && s.ConnectionId != null)
            .ToDictionaryAsync(s => s.Id, s => s.ConnectionId!.Value, ct);
        var connectionIds = connectionOf.Values.Distinct().ToList();
        var connections = await db.Connections.AsNoTracking().Where(c => connectionIds.Contains(c.Id) && !c.IsSample && c.CredentialsCiphertext != null)
            .ToDictionaryAsync(c => c.Id, ct);

        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var c in candidates.DistinctBy(c => c.Item.Id))
        {
            if (c.SignalId is not { } sid || !connectionOf.TryGetValue(sid, out var cid) || !connections.TryGetValue(cid, out var connection))
            {
                continue;
            }

            var record = TwentyTickets.RecordId(c.ExternalId);
            var ticket = await ReadTicketAsync(connection.CredentialsCiphertext!, record, ct);
            if (ticket is not { } t)
            {
                continue;
            }

            var item = c.Item;
            var status = t.TryGetProperty("status", out var st) && st.ValueKind == System.Text.Json.JsonValueKind.String ? st.GetString() : null;
            if (status is "SOLVED" or "CLOSED")
            {
                Close(item, now, "Solved in Twenty");
            }
            else if (TwentyTickets.OnUs(t))
            {
                if (item.Status == WorkStatus.Waiting)
                {
                    // The customer wrote again: when that is already a newer task of theirs, this round is over.
                    var round = TwentyTickets.IdPrefix + record + ":";
                    var carriedOn = await db.WorkItemSources.AnyAsync(s => s.WorkItemId != item.Id && s.ExternalId.StartsWith(round)
                        && db.WorkItems.Any(w => w.Id == s.WorkItemId && w.OwnerId == userId && w.Status == WorkStatus.Open), ct);
                    if (carriedOn)
                    {
                        Close(item, now, "Carried on in a newer task");
                    }
                    else
                    {
                        item.Status = WorkStatus.Open;
                        item.UpdatedAt = now;
                        db.PlanEvents.Add(new PlanEvent { OrgId = item.OrgId, WorkItemId = item.Id, UserId = userId, Kind = PlanEventKind.Reopened, Reason = "On us again in Twenty", At = now });
                    }

                    changed = true;
                }

                continue;
            }
            else if (item.Status == WorkStatus.Open)
            {
                item.Status = WorkStatus.Waiting;
                item.WaitingUntil = null;
                item.UpdatedAt = now;
                db.PlanEvents.Add(new PlanEvent
                {
                    OrgId = item.OrgId, WorkItemId = item.Id, UserId = userId, Kind = PlanEventKind.Waiting, ReasonCode = MoveReasons.WaitingOnSomeone,
                    Reason = $"{status ?? "Not ours"} in Twenty", At = now,
                });
            }
            else
            {
                continue;
            }

            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }

        void Close(WorkItem item, DateTimeOffset at, string why)
        {
            item.Status = WorkStatus.Done;
            item.WaitingUntil = null;
            item.CompletedAt = at;
            item.UpdatedAt = at;
            db.PlanEvents.Add(new PlanEvent { OrgId = item.OrgId, WorkItemId = item.Id, UserId = userId, Kind = PlanEventKind.Completed, ReasonCode = SettledInSource, Reason = why, At = at });
        }
    }

    private async Task<System.Text.Json.JsonElement?> ReadTicketAsync(string cipher, string record, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            var session = new ConnectorSession(protector.Unprotect(cipher), null);
            return await twenty.GetAsync(TwentySettings.FromJson(session.Credentials), TwentyTickets.ObjectName, record, timeout.Token);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Can't tell: the person answers it themselves.
            log.LogInformation("Cleanup: Twenty ticket read failed ({Error})", e.GetType().Name);
            return null;
        }
    }

    private async Task StopClockAsync(Guid taskId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == taskId && e.End == null).ToListAsync(ct))
        {
            entry.End = now;
        }
    }

    /// <summary>One source per task to show (the first added), as a chip linking out.</summary>
    private async Task<Dictionary<Guid, CleanupSourceDto>> SourcesAsync(List<Guid> ids, CancellationToken ct) =>
        (await db.WorkItemSources.AsNoTracking().Where(s => ids.Contains(s.WorkItemId)).OrderBy(s => s.AddedAt).ToListAsync(ct))
        .GroupBy(s => s.WorkItemId)
        .ToDictionary(g => g.Key, g => g.First() is var s ? new CleanupSourceDto(s.Provider, s.Title, s.Url) : null!);

    private async Task<List<WorkingPeriod>> PeriodsAsync(Guid userId, CancellationToken ct)
    {
        var own = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == userId).Select(h => h.Periods).SingleOrDefaultAsync(ct);
        if (own is not null)
        {
            return own;
        }

        var orgId = db.CurrentOrgId!.Value;
        return (await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == orgId, ct)).Week();
    }

    /// <summary>The person's next working days after today, skipping days they are away.</summary>
    private async Task<List<DateOnly>> WorkingDaysAsync(Actor me, CancellationToken ct)
    {
        var periods = await PeriodsAsync(me.Id, ct);
        var today = me.Today(clock);
        var from = PlanningCalendar.At(today.AddDays(1), TimeOnly.MinValue, me.TimeZone);
        var leave = await db.CalendarEvents.AsNoTracking()
            .Where(e => e.UserId == me.Id && e.Kind == CalendarEventKind.Leave && e.End > from && e.Start < from.AddDays(30))
            .Select(e => new { e.Start, e.End }).ToListAsync(ct);
        var days = new List<DateOnly>();
        for (var day = today.AddDays(1); days.Count < DaysOffered && day <= today.AddDays(30); day = day.AddDays(1))
        {
            if (!periods.Any(p => p.Day == day.DayOfWeek && p.End > p.Start))
            {
                continue;
            }

            var noon = PlanningCalendar.At(day, new TimeOnly(12, 0), me.TimeZone);
            if (!leave.Any(l => l.Start <= noon && l.End > noon))
            {
                days.Add(day);
            }
        }

        return days;
    }

    private static TimeOnly StartTime(DateOnly day, List<WorkingPeriod> periods) =>
        periods.Where(p => p.Day == day.DayOfWeek && p.End > p.Start).Select(p => p.Start).DefaultIfEmpty(new TimeOnly(9, 0)).Min();

    private static DateTimeOffset EndOfDay(DateOnly day, List<WorkingPeriod> periods, TimeZoneInfo zone) =>
        PlanningCalendar.At(day, periods.Where(p => p.Day == day.DayOfWeek && p.End > p.Start).Select(p => p.End).DefaultIfEmpty(new TimeOnly(17, 0)).Max(), zone);
}
