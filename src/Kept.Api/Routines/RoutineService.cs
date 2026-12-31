using Kept.Api.Acceptance;
using Kept.Api.Member;
using Kept.Api.Notifications;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Teams;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Routines;

/// <summary>What a routine is: the fields its creator sets, from the web form or the chatbot alike.</summary>
public sealed record RoutineFields(string Title, Cadence Cadence, int? DayOfMonth, DayOfWeek? Weekday, int LeadDays, int EffortMinutes, string? Notes = null);

/// <summary>How one cycle went: still open, done (by its due time or after it), overdue, or dropped.</summary>
public enum CycleOutcome
{
    Open = 0,
    Done = 1,
    DoneLate = 2,
    Overdue = 3,
    Dropped = 4,
}

/// <param name="Due">The day it is actually due (moved onto the owner's working days).</param>
/// <param name="Cycle">The nominal due day it is the cycle of (the 31st, when that was a Friday off).</param>
public sealed record RoutineCycleDto(DateOnly Due, DateOnly Cycle, Guid TaskId, CycleOutcome Outcome, DateTimeOffset DeadlineAt, DateTimeOffset? CompletedAt);

/// <param name="From">Who set it up, when that is someone else (the owner's manager).</param>
/// <param name="CanChange">The caller may edit, pause and stop it (<see cref="RoutineService.CanChange"/>).</param>
/// <param name="NextDue">The day the next cycle not yet done is actually due, while it runs or waits to be accepted.</param>
/// <param name="Cycles">The latest cycles, newest first: whether this month's invoices went out.</param>
public sealed record RoutineDto(Guid Id, string Title, string? Notes, Cadence Cadence, int? DayOfMonth, DayOfWeek? Weekday, int LeadDays,
    int EffortMinutes, int? OwnerEffortMinutes, RoutineState State, Guid OwnerId, string Owner, Guid CreatedById, string? From, bool CanChange,
    DateOnly? NextDue, DateOnly? NextAppears, IReadOnlyList<RoutineCycleDto> Cycles);

/// <summary>
/// Routines (<see cref="Routine"/>): who may set one up and change it, and the cycles. Each cycle's task is made once
/// (a unique index on routine and due day), on the day it appears in the owner's own time zone, by the routines job
/// every few minutes and straight away when a routine is created or accepted inside its window. A due day that isn't one
/// of the owner's working days (their saved hours, else the company week) moves to their next working day, 17:00, and
/// the task appears its lead days before that day; the cycle keeps its nominal day as its identity, so a move never
/// duplicates or skips one. The task carries the
/// routine's deadline and effort and an open commitment: the owner agreed to the routine once (or set it up
/// themselves), so each cycle is planned, kept or missed with no further click.
/// <para>A routine someone else gave the person is pushed to them once ("routine:{id}", by the notify job), with an
/// Accept button posted back with a single-use token (<see cref="AnswerAsync"/>) and Open; any answer, a pause or a
/// stop clears it.</para>
/// </summary>
public sealed class RoutineService(KeptDbContext db, PlanningService planning, TimeProvider clock, ILogger<RoutineService> log)
{
    public const int CyclesShown = 6;

    /// <summary>The key of the push asking the owner to accept a routine: "routine:{id}".</summary>
    public const string NotificationPrefix = "routine:";

    /// <summary>The routine's form in the owner's Needs attention, as a push opens it.</summary>
    public static string AttentionUrl(Guid routineId) => $"/today?attention=r:{routineId}&from=push";

    /// <summary>The routine a push is about ("routine:{id}"), else null.</summary>
    public static Guid? FromNotification(Notification n) =>
        n.Key.StartsWith(NotificationPrefix, StringComparison.Ordinal) && Guid.TryParse(n.Key[NotificationPrefix.Length..], out var id) ? id : null;

    /// <summary>Lead days when the creator gives none: three for a monthly routine, one for a weekly one.</summary>
    public static int DefaultLeadDays(Cadence cadence) => cadence == Cadence.Monthly ? 3 : 1;

    public static Dictionary<string, string[]> Validate(RoutineFields f)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(f.Title) || f.Title.Trim().Length > Routine.MaxTitleLength)
        {
            errors["title"] = ["Give it a title of up to 300 characters."];
        }

        if (f.Notes?.Length > Routine.MaxNotesLength)
        {
            errors["notes"] = ["Notes can be up to 2,000 characters."];
        }

        if (f.Cadence == Cadence.Monthly && f.DayOfMonth is not (>= 1 and <= 31))
        {
            errors["dayOfMonth"] = ["A monthly routine is due on a day from 1 to 31."];
        }

        if (f.Cadence == Cadence.Weekly && f.Weekday is null)
        {
            errors["weekday"] = ["A weekly routine is due on a weekday."];
        }

        var maxLead = f.Cadence == Cadence.Monthly ? Routine.MaxMonthlyLeadDays : Routine.MaxWeeklyLeadDays;
        if (f.LeadDays < 0 || f.LeadDays > maxLead)
        {
            errors["leadDays"] = [$"The task appears 0 to {maxLead} days before it is due."];
        }

        if (f.EffortMinutes is < 1 or > WorkItem.MaxEffortSeconds / 60)
        {
            errors["effortMinutes"] = ["Effort runs from 1 minute to 7 days."];
        }

        return errors;
    }

    /// <summary>Copies the fields on; returns whether the due day or lead days changed (what decides the cycles).</summary>
    public static bool Apply(Routine r, RoutineFields f)
    {
        var timing = r.Cadence != f.Cadence || r.LeadDays != f.LeadDays
            || (f.Cadence == Cadence.Monthly ? r.DayOfMonth != f.DayOfMonth : r.Weekday != f.Weekday);
        r.Title = f.Title.Trim();
        r.Notes = string.IsNullOrWhiteSpace(f.Notes) ? null : f.Notes.Trim();
        r.Cadence = f.Cadence;
        r.DayOfMonth = f.Cadence == Cadence.Monthly ? f.DayOfMonth : null;
        r.Weekday = f.Cadence == Cadence.Weekly ? f.Weekday : null;
        r.LeadDays = f.LeadDays;
        r.EffortMinutes = f.EffortMinutes;
        return timing;
    }

    /// <summary>Yourself, always; someone else only as their manager (an admin: anyone in the org).</summary>
    public async Task<bool> CanSetUpForAsync(Actor me, Guid ownerId, CancellationToken ct) =>
        ownerId == me.Id || (me.IsManager && await me.ManagedPeople(db).AnyAsync(id => id == ownerId, ct));

    /// <summary>
    /// Who edits, pauses, resumes and stops a routine: whoever created it, the owner's managers (of a team they are in)
    /// and admins. Never the owner of one someone else gave them: they accept or decline it, nothing more.
    /// </summary>
    public static bool CanChange(Actor me, Routine r, bool managesOwner) =>
        !(r.OwnerId == me.Id && r.FromSomeoneElse) && (r.CreatedById == me.Id || me.IsAdmin || (me.IsManager && managesOwner));

    public async Task<bool> CanChangeAsync(Actor me, Routine r, CancellationToken ct) =>
        CanChange(me, r, me.IsManager && await me.ManagedPeople(db).AnyAsync(id => id == r.OwnerId, ct));

    /// <summary>The owner's working days: their saved hours, else the company week.</summary>
    public Task<List<DayOfWeek>> WorkDaysAsync(Guid ownerId, CancellationToken ct) => Templates.TemplateWriter.WorkDaysAsync(db, ownerId, ct);

    /// <summary>The routines the caller may see: their own, the ones they set up, and (managers) those of the people they manage.</summary>
    public IQueryable<Routine> Visible(Actor me)
    {
        var managed = me.IsManager ? me.ManagedPeople(db) : db.Users.Where(_ => false).Select(u => u.Id);
        return db.Routines.Where(r => r.OwnerId == me.Id || r.CreatedById == me.Id || managed.Contains(r.OwnerId));
    }

    public async Task<Routine> CreateAsync(Actor me, Guid ownerId, RoutineFields fields, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var self = ownerId == me.Id;
        var routine = new Routine
        {
            OrgId = me.OrgId, OwnerId = ownerId, CreatedById = me.Id, Title = "",
            State = self ? RoutineState.Active : RoutineState.Proposed, AcceptedAt = self ? now : null, CreatedAt = now, UpdatedAt = now,
        };
        Apply(routine, fields);
        db.Routines.Add(routine);
        await db.SaveChangesAsync(ct);
        // Your own routine starts now: inside its window, this cycle's task is in your plan straight away.
        await CycleAsync(routine, ct);
        return routine;
    }

    /// <summary>
    /// The creator's edit. It applies to the cycles to come and to the current one while it is still open and not
    /// past its time: that task takes the new title, notes, estimate and (when the due day changed) the new due day, so
    /// a cycle never ends up with two tasks.
    /// </summary>
    public async Task UpdateAsync(Routine routine, RoutineFields fields, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var timing = Apply(routine, fields);
        routine.UpdatedAt = now;
        var zone = await ZoneAsync(routine.OwnerId, ct);
        var today = MemberWork.LocalDate(now, zone);
        var current = await db.WorkItems.Where(i => i.RoutineId == routine.Id && i.Status == WorkStatus.Open && i.DeadlineAt > now)
            .OrderByDescending(i => i.RoutineDue).FirstOrDefaultAsync(ct);
        if (current is not null)
        {
            current.Title = routine.Title;
            current.Notes = routine.Notes;
            if (routine.FromSomeoneElse)
            {
                current.ManagerEffortSeconds = routine.EffortMinutes * 60;
            }
            else
            {
                current.EffortSeconds = routine.EffortMinutes * 60;
            }

            var next = routine.NextCycle(today, await WorkDaysAsync(routine.OwnerId, ct));
            if (timing && next.Cycle != current.RoutineDue && !await db.WorkItems.AnyAsync(i => i.RoutineId == routine.Id && i.RoutineDue == next.Cycle, ct))
            {
                current.RoutineDue = next.Cycle;
                current.DeadlineAt = PlanningCalendar.At(next.Due, Routine.DueTime, zone);
                await db.Commitments.Where(c => c.WorkItemId == current.Id && c.State == CommitmentState.Open)
                    .ExecuteUpdateAsync(x => x.SetProperty(c => c.DueAt, current.DeadlineAt!.Value), ct);
            }

            current.UpdatedAt = now;
            db.PlanEvents.Add(new PlanEvent { OrgId = routine.OrgId, WorkItemId = current.Id, UserId = routine.OwnerId, ActorId = routine.CreatedById, Kind = PlanEventKind.Updated, At = now, Reason = "The routine changed." });
        }

        await db.SaveChangesAsync(ct);
        if (current is not null)
        {
            await MemberWork.ReplanAsync(planning, routine.OwnerId, ct, today, MemberWork.LocalDate(current.DeadlineAt!.Value, zone));
        }

        await CycleAsync(routine, ct);
    }

    /// <summary>The owner's yes: once, for every cycle to come. This cycle's task appears now if it is inside its window.</summary>
    public async Task AcceptAsync(Routine routine, int? estimateMinutes, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        routine.State = RoutineState.Active;
        routine.AcceptedAt = now;
        routine.OwnerEffortMinutes = estimateMinutes;
        routine.UpdatedAt = now;
        await AnsweredAsync(routine, now, ct);
        await db.SaveChangesAsync(ct);
        await CycleAsync(routine, ct);
    }

    /// <summary>The owner's no: back to whoever set it up, who sees it declined on the Person page.</summary>
    public async Task DeclineAsync(Routine routine, CancellationToken ct)
    {
        routine.State = RoutineState.Declined;
        routine.UpdatedAt = clock.GetUtcNow();
        await AnsweredAsync(routine, routine.UpdatedAt, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Pause (while it runs or waits to be accepted), resume a paused one (back to waiting if it was never accepted),
    /// or stop. False when that isn't a step from where it is. The task of a cycle already made stays.
    /// </summary>
    public async Task<bool> SetStateAsync(Routine routine, RoutineState next, CancellationToken ct)
    {
        var allowed = next switch
        {
            RoutineState.Paused => routine.State is RoutineState.Active or RoutineState.Proposed,
            RoutineState.Active => routine.State == RoutineState.Paused,
            RoutineState.Stopped => routine.State != RoutineState.Stopped,
            _ => false,
        };
        if (!allowed)
        {
            return false;
        }

        routine.State = next == RoutineState.Active && routine.AcceptedAt is null ? RoutineState.Proposed : next;
        routine.UpdatedAt = clock.GetUtcNow();
        if (routine.State != RoutineState.Proposed)
        {
            await AnsweredAsync(routine, routine.UpdatedAt, ct);
        }

        await db.SaveChangesAsync(ct);
        await CycleAsync(routine, ct);
        return true;
    }

    /// <summary>No longer waiting to be accepted: the push's Accept button stops working, and the push, if still in the outbox, isn't sent.</summary>
    private async Task AnsweredAsync(Routine routine, DateTimeOffset now, CancellationToken ct)
    {
        routine.AcceptTokenExpiresAt = null;
        var key = $"{NotificationPrefix}{routine.Id}";
        await db.Notifications.Where(n => n.UserId == routine.OwnerId && n.Key == key && n.Outcome == NotificationOutcome.Pending)
            .ExecuteUpdateAsync(x => x.SetProperty(n => n.Outcome, NotificationOutcome.Stale).SetProperty(n => n.SentAt, now), ct);
    }

    // ---------- the push's Accept button ----------

    /// <summary>A fresh single-use token for the push's Accept button, while the routine still waits to be accepted; only its hash is kept.</summary>
    public async Task<string?> IssueTokenAsync(Guid routineId, DateTimeOffset now, CancellationToken ct)
    {
        var routine = await db.Routines.SingleOrDefaultAsync(r => r.Id == routineId && r.State == RoutineState.Proposed && r.CreatedById != r.OwnerId, ct);
        if (routine is null)
        {
            return null;
        }

        var token = AcceptanceService.Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        routine.AcceptTokenHash = CheckInService.Hash(token);
        routine.AcceptTokenExpiresAt = now + AcceptanceService.TokenLifetime;
        await db.SaveChangesAsync(ct);
        return token;
    }

    /// <summary>
    /// Accept from the push: the routine is accepted with the estimate of whoever set it up, as if the owner pressed
    /// Accept in Needs attention. The token is claimed first, atomically, so it works once, and only while the routine
    /// still waits (not after it was accepted, declined, paused or stopped). Run with the token's org in scope.
    /// </summary>
    public async Task<CheckInAnswer> AnswerAsync(Guid routineId, string action, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var found = await db.Routines.AsNoTracking().Where(r => r.Id == routineId).Select(r => new { r.OwnerId, r.State }).SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return new(CheckInAnswerStatus.NotFound);
        }

        var person = await NotifyPerson.LoadAsync(db, found.OwnerId, ct);
        var text = new NotificationText(person.Language, person.Zone);
        var url = $"/today?attention=r:{routineId}";
        if (action != "accept")
        {
            return new(CheckInAnswerStatus.Invalid, Url: url);
        }

        // Claimed by clearing its expiry: the hash stays, so a second press finds it and hears "already answered".
        var claimed = await db.Routines.Where(r => r.Id == routineId && r.AcceptTokenExpiresAt > now && r.State == RoutineState.Proposed)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.AcceptTokenExpiresAt, (DateTimeOffset?)null), ct);
        if (claimed == 0)
        {
            return new(CheckInAnswerStatus.Gone, text.S(found.State is RoutineState.Declined or RoutineState.Stopped or RoutineState.Paused ? "r:closed" : "r:used"), url);
        }

        var routine = await db.Routines.SingleAsync(r => r.Id == routineId, ct);
        await AcceptAsync(routine, null, ct);
        return new(CheckInAnswerStatus.Ok, text.S("r:routineAccepted"), url);
    }

    /// <summary>The routines job for the current org: makes each running routine's task for the cycle that has appeared.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var running = await db.Routines.Where(r => r.State == RoutineState.Active).OrderBy(r => r.CreatedAt).ToListAsync(ct);
        foreach (var routine in running)
        {
            try
            {
                await CycleAsync(routine, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One routine failing must not keep the others' tasks from appearing.
                log.LogWarning(e, "Routine {Routine} cycle failed", routine.Id);
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// Makes the task of each cycle open today in the owner's zone, unless it exists, the routine isn't running, or the
    /// cycle's due time has already passed (a cycle is never created late). Then replans the owner's week. Returns the
    /// tasks made (usually none or one).
    /// </summary>
    public async Task<List<WorkItem>> CycleAsync(Routine routine, CancellationToken ct)
    {
        var made = new List<WorkItem>();
        if (routine.State != RoutineState.Active)
        {
            return made;
        }

        var zone = await ZoneAsync(routine.OwnerId, ct);
        var now = clock.GetUtcNow();
        var today = MemberWork.LocalDate(now, zone);
        foreach (var cycle in routine.OpenCycles(today, await WorkDaysAsync(routine.OwnerId, ct)))
        {
            var deadline = PlanningCalendar.At(cycle.Due, Routine.DueTime, zone);
            if (deadline <= now || await db.WorkItems.AnyAsync(i => i.RoutineId == routine.Id && i.RoutineDue == cycle.Cycle, ct))
            {
                continue;
            }

            if (await MakeAsync(routine, cycle, deadline, now, ct) is { } item)
            {
                made.Add(item);
            }
        }

        if (made.Count > 0)
        {
            await MemberWork.ReplanAsync(planning, routine.OwnerId, ct, [today, .. made.Select(i => MemberWork.LocalDate(i.DeadlineAt!.Value, zone))]);
        }

        return made;
    }

    private async Task<WorkItem?> MakeAsync(Routine routine, RoutineCycle cycle, DateTimeOffset deadline, DateTimeOffset now, CancellationToken ct)
    {
        var effort = (routine.OwnerEffortMinutes ?? routine.EffortMinutes) * 60;
        var item = new WorkItem
        {
            OrgId = routine.OrgId,
            OwnerId = routine.OwnerId,
            // A manager's routine shows "From Dana", like work they assigned.
            CreatedById = routine.CreatedById,
            Title = routine.Title,
            Notes = routine.Notes,
            TimeClass = TimeClass.DeadlineBound,
            Horizon = Horizon.ThisWeek,
            DeadlineAt = deadline,
            EffortSeconds = routine.FromSomeoneElse ? routine.OwnerEffortMinutes * 60 : effort,
            ManagerEffortSeconds = routine.FromSomeoneElse ? routine.EffortMinutes * 60 : null,
            MinBlockMinutes = Math.Min(routine.EffortMinutes, 30),
            Splittable = routine.EffortMinutes > 60,
            RoutineId = routine.Id,
            // The nominal day: which cycle this is, whatever day it moved to.
            RoutineDue = cycle.Cycle,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.WorkItems.Add(item);
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = routine.OrgId, WorkItemId = item.Id, UserId = routine.OwnerId, Kind = PlanEventKind.Created, At = now,
            Reason = cycle.Due == cycle.Cycle ? $"This cycle of the routine, due {cycle.Due:yyyy-MM-dd}."
                : $"This cycle of the routine, due {cycle.Cycle:yyyy-MM-dd}, moved to the next working day, {cycle.Due:yyyy-MM-dd}.",
        });
        db.Commitments.Add(new Commitment
        {
            OrgId = routine.OrgId, WorkItemId = item.Id, CommittedById = routine.OwnerId, DueAt = deadline,
            EstimateSeconds = item.EffectiveEffortSeconds, State = CommitmentState.Open, CreatedAt = now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
            return item;
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Another replica (or an accept) made this cycle's task first.
            db.ChangeTracker.Clear();
            return null;
        }
    }

    public async Task<List<RoutineDto>> DtosAsync(Actor me, IReadOnlyList<Routine> routines, CancellationToken ct)
    {
        var ids = routines.Select(r => r.Id).ToList();
        var peopleIds = routines.SelectMany(r => new[] { r.OwnerId, r.CreatedById }).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => peopleIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new { u.DisplayName, u.TimeZone }, ct);
        var tasks = await db.WorkItems.AsNoTracking().Where(i => i.RoutineId != null && ids.Contains(i.RoutineId.Value))
            .Select(i => new { RoutineId = i.RoutineId!.Value, Due = i.RoutineDue!.Value, i.Id, i.Status, i.DeadlineAt, i.CompletedAt })
            .ToListAsync(ct);
        var now = clock.GetUtcNow();
        var orgZone = await OrgZoneAsync(me.OrgId, ct);
        var owners = routines.Select(r => r.OwnerId).Distinct().ToList();
        var workDays = new Dictionary<Guid, List<DayOfWeek>>();
        foreach (var o in owners)
        {
            workDays[o] = await WorkDaysAsync(o, ct);
        }

        var managed = me.IsManager ? (await me.ManagedPeople(db).Where(id => owners.Contains(id)).ToListAsync(ct)).ToHashSet() : [];

        return [.. routines.Select(r =>
        {
            var zone = people.TryGetValue(r.OwnerId, out var owner) && TimeZoneInfo.TryFindSystemTimeZoneById(owner.TimeZone, out var z) ? z : orgZone;
            var cycles = tasks.Where(x => x.RoutineId == r.Id).OrderByDescending(x => x.Due).Take(CyclesShown).Select(x =>
            {
                var deadline = x.DeadlineAt ?? PlanningCalendar.At(x.Due, Routine.DueTime, zone);
                var outcome = x.Status switch
                {
                    WorkStatus.Done => x.CompletedAt > deadline ? CycleOutcome.DoneLate : CycleOutcome.Done,
                    WorkStatus.Dropped => CycleOutcome.Dropped,
                    _ => deadline < now ? CycleOutcome.Overdue : CycleOutcome.Open,
                };
                return new RoutineCycleDto(MemberWork.LocalDate(deadline, zone), x.Due, x.Id, outcome, deadline, x.CompletedAt);
            }).ToList();

            RoutineCycle? next = null;
            if (r.State is RoutineState.Active or RoutineState.Proposed or RoutineState.Paused)
            {
                var cycle = r.NextCycle(MemberWork.LocalDate(now, zone), workDays[r.OwnerId]);
                // Done early (or past its time today): the cycle after it is next.
                if (cycles.Any(c => c.Cycle == cycle.Cycle && c.Outcome is not CycleOutcome.Open) || PlanningCalendar.At(cycle.Due, Routine.DueTime, zone) <= now)
                {
                    cycle = r.NextCycle(cycle.Due.AddDays(1), workDays[r.OwnerId]);
                }

                next = cycle;
            }

            return new RoutineDto(r.Id, r.Title, r.Notes, r.Cadence, r.DayOfMonth, r.Weekday, r.LeadDays, r.EffortMinutes, r.OwnerEffortMinutes, r.State,
                r.OwnerId, owner?.DisplayName ?? "", r.CreatedById, r.FromSomeoneElse ? people.GetValueOrDefault(r.CreatedById)?.DisplayName : null,
                CanChange(me, r, managed.Contains(r.OwnerId)), next?.Due, next?.Appears(r.LeadDays), cycles);
        })];
    }

    /// <summary>The owner's time zone, else the org's.</summary>
    public async Task<TimeZoneInfo> ZoneAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.Where(u => u.Id == userId).Select(u => new { u.OrgId, u.TimeZone }).SingleAsync(ct);
        return TimeZoneInfo.TryFindSystemTimeZoneById(user.TimeZone ?? "", out var zone) ? zone : await OrgZoneAsync(user.OrgId, ct);
    }

    private async Task<TimeZoneInfo> OrgZoneAsync(Guid orgId, CancellationToken ct)
    {
        var id = await db.Organisations.Where(o => o.Id == orgId).Select(o => o.TimeZone).FirstOrDefaultAsync(ct);
        return TeamLoadService.Zone(id ?? "UTC");
    }
}
