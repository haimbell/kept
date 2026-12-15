using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Calendar;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// The person's week in the shape of their own (WeekDto), as their manager may see it. FromYou: tasks the viewer gave
/// them. PastWindow: tasks moved past their window this week. Rooms: per day, room kept for constants (never in time).
/// </summary>
public sealed record PersonPlanDto(WeekDto Week, IReadOnlyList<Guid> FromYou, IReadOnlyList<Guid> PastWindow, IReadOnlyDictionary<DateOnly, List<KnownRoomDto>> Rooms);

/// <summary>
/// GET /api/people/{id}/plan?start=: the Person screen's calendar, drawn like the person's own Today and Week. Built by
/// the same <see cref="PlanViewBuilder"/> from the same plan, then cut to what a manager may see (<see cref="Redact"/>).
/// Same access as the week (<see cref="TeamAccess.CanSeePersonAsync"/>).
/// </summary>
public sealed class PersonPlanModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/people/{id:guid}/plan", async (Guid id, DateOnly? start, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, PlanViewBuilder views, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanSeePersonAsync(db, id, ct))
            {
                return await db.Users.AnyAsync(u => u.Id == id && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound();
            }

            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, ct);
            var date = start ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TeamLoadService.Zone(user.TimeZone)).DateTime);
            var outcome = await planning.PlanAsync(id, date, ReplanMode.Week, ct);
            var own = await views.WeekAsync(outcome, ct);

            // Their open tasks they started: Start on a check-in or the task panel records time; a block that only passed doesn't.
            var open = outcome.Inputs.Tasks.Keys.ToList();
            var started = (await db.TimeEntries.AsNoTracking()
                    .Where(e => e.UserId == id && e.WorkItemId != null && open.Contains(e.WorkItemId.Value))
                    .Select(e => e.WorkItemId!.Value).Distinct().ToListAsync(ct))
                .ToHashSet();
            var doneIds = own.Days.SelectMany(d => d.Blocks).Select(b => b.Task).OfType<BlockTaskDto>().Where(t => t.Done).Select(t => t.Id).Distinct().ToList();
            var done = await db.WorkItems.AsNoTracking().Where(w => doneIds.Contains(w.Id))
                .Select(w => new { w.Id, w.Private, w.CreatedById }).ToListAsync(ct);
            var privateCalendars = (await db.Connections.AsNoTracking().Where(c => c.UserId == id && c.Private).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
            var week = Redact(own, outcome, id, new PlanSight(started, done.Where(w => w.Private).Select(w => w.Id).ToHashSet(), privateCalendars));

            var shown = week.Days.SelectMany(d => d.Blocks).Select(b => b.Task?.Id).OfType<Guid>().ToHashSet();
            var fromYou = outcome.Inputs.Tasks.Values.Where(t => shown.Contains(t.Id) && t.CreatedById == me.Id && t.OwnerId != me.Id).Select(t => t.Id)
                .Concat(done.Where(w => shown.Contains(w.Id) && w.CreatedById == me.Id && id != me.Id).Select(w => w.Id)).ToList();
            var from = outcome.Inputs.Days[0].Start;
            var pastWindow = await db.PlanEvents.AsNoTracking()
                .Where(e => e.Kind == PlanEventKind.MovedPastWindow && e.WorkItemId != null && shown.Contains(e.WorkItemId.Value) && e.At >= from.AddDays(-7))
                .Select(e => e.WorkItemId!.Value).Distinct().ToListAsync(ct);
            var rooms = outcome.Inputs.Days.ToDictionary(d => d.Date, d => PersonWeekModule.Rooms(outcome, d));
            return Results.Ok(new PersonPlanDto(week, fromYou, pastWindow, rooms));
        }).RequireAuthorization();

    /// <summary>
    /// What a manager may see of someone's own week. Their tasks and recurring work stay as they are, done work included
    /// (its title, its type and the done mark), each task's block with its state (<see cref="BlockDto.State"/>) and where
    /// it came from as a kind only (who gave it, an issue key, but never an email's summary or a link). Meetings keep their
    /// title, never their link; meetings from a calendar they marked Private and their private work show only as
    /// <see cref="WorkItem.PrivateTitle"/> stretches. Constants they show as busy and the past blocks of work that is gone
    /// (dropped, or someone else's now) are merged into plain busy stretches so nothing inside can be told apart; leave and
    /// holidays show without their title; other all-day notes, shoulders, constants in time and "now" are left out. The
    /// report keeps only what concerns visible tasks.
    /// </summary>
    internal static WeekDto Redact(WeekDto week, PlanOutcome outcome, Guid ownerId, PlanSight sight)
    {
        var inputs = outcome.Inputs;
        bool Private(BlockDto b) => b.Task is { } t && (t.Done
            ? sight.PrivateDone.Contains(t.Id)
            : !inputs.Tasks.TryGetValue(t.Id, out var item) || item.Private || item.OwnerId != ownerId);
        // A past block of work that is gone carries neither a task nor recurring work (PlanViewBuilder).
        static bool Gone(BlockDto b) => b.Task is null && b.Recurring is null;
        string? State(BlockTaskDto? t) => t is null ? null : t.Done ? "done" : sight.Started.Contains(t.Id) ? "started" : "notStarted";
        var privateEvents = inputs.Events.Where(e => e.ConnectionId is { } c && sight.PrivateCalendars.Contains(c)).Select(e => e.Id).ToHashSet();
        var busyConstants = outcome.Plan.Constants
            .Where(c => inputs.Constants.TryGetValue(c.ConstantId, out var k) && k.ManagerSees == ConstantVisibility.Busy && k.TeamId is null)
            .Select(c => new Interval(c.Start, c.End)).ToList();
        var visible = new HashSet<Guid>();

        DayDto Day(DayDto d)
        {
            var bounds = new Interval(d.DayStart, d.DayEnd);
            List<Interval> Stretches(IEnumerable<Interval> spans) => IntervalMath.Intersect(IntervalMath.Normalise(spans), [bounds]);
            static Interval Span(BlockDto b) => new(b.Start, b.End);
            EventDto Busy(Interval i, string title) =>
                new(Guid.CreateVersion7(i.Start), title, i.Start, i.End, false, CalendarEventKind.Meeting, true, MeetingAudience.None, Lateness.LateIsOk, null);

            var blocks = d.Blocks.Where(b => !Private(b) && !Gone(b)).Select(b => b with
            {
                Overlaps = null,
                Task = b.Task is null ? null : b.Task with { Sources = [.. b.Task.Sources.Select(s => new SourceDto(s.Kind, s.Kind is "person" or "jira" or "github" ? s.Label : null, null))] },
                State = State(b.Task),
            }).ToList();
            foreach (var b in blocks)
            {
                if (b.Task is { } t) visible.Add(t.Id);
            }

            var meetings = d.Events.Where(e => e.Kind == CalendarEventKind.Meeting && !e.AllDay).ToList();
            var personal = Stretches(meetings.Where(e => privateEvents.Contains(e.Id)).Select(e => new Interval(e.Start, e.End))
                .Concat(d.Blocks.Where(Private).Select(Span)));
            var busy = Stretches(d.Blocks.Where(Gone).Select(Span).Concat(busyConstants));
            var events = meetings.Where(e => !privateEvents.Contains(e.Id)).Select(e => e with { Url = null })
                .Concat(personal.Select(i => Busy(i, WorkItem.PrivateTitle)))
                .Concat(busy.Select(i => Busy(i, "")))
                .Concat(d.Events.Where(e => e.Kind.IsOff()).Select(e => new EventDto(Guid.CreateVersion7(e.Start), "", e.Start, e.End, e.AllDay, CalendarEventKind.Leave, true, MeetingAudience.None, Lateness.LateIsOk, null, e.BlocksOverride)))
                .OrderBy(e => e.Start).ToList();
            return d with { Events = events, Blocks = blocks, Shoulders = [], Constants = [], Now = null, Report = null };
        }

        var days = week.Days.Select(Day).ToList();
        var report = week.Report with
        {
            NotFitted = [.. week.Report.NotFitted.Where(n => n.TaskId is { } t ? inputs.Tasks.TryGetValue(t, out var i) && !i.Private : n.RecurringId is not null)],
            AtRisk = [.. week.Report.AtRisk.Where(a => inputs.Tasks.TryGetValue(a.TaskId, out var i) && !i.Private)],
            Moves = [],
        };
        return week with { Days = days, Report = report };
    }
}

/// <summary>
/// What <see cref="PersonPlanModule.Redact"/> needs to know beyond the plan. Started: their open tasks with time behind
/// them (a block that began before now, or time tracked). PrivateDone: their done work that is private. PrivateCalendars:
/// the calendar connections they marked Private.
/// </summary>
internal sealed record PlanSight(IReadOnlySet<Guid> Started, IReadOnlySet<Guid> PrivateDone, IReadOnlySet<Guid> PrivateCalendars);
