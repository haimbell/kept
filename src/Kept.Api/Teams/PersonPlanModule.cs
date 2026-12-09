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
            var week = Redact(await views.WeekAsync(outcome, ct), outcome, id);

            var shown = week.Days.SelectMany(d => d.Blocks).Select(b => b.Task?.Id).OfType<Guid>().ToHashSet();
            var fromYou = outcome.Inputs.Tasks.Values.Where(t => shown.Contains(t.Id) && t.CreatedById == me.Id && t.OwnerId != me.Id).Select(t => t.Id).ToList();
            var from = outcome.Inputs.Days[0].Start;
            var pastWindow = await db.PlanEvents.AsNoTracking()
                .Where(e => e.Kind == PlanEventKind.MovedPastWindow && e.WorkItemId != null && shown.Contains(e.WorkItemId.Value) && e.At >= from.AddDays(-7))
                .Select(e => e.WorkItemId!.Value).Distinct().ToListAsync(ct);
            var rooms = outcome.Inputs.Days.ToDictionary(d => d.Date, d => PersonWeekModule.Rooms(outcome, d));
            return Results.Ok(new PersonPlanDto(week, fromYou, pastWindow, rooms));
        }).RequireAuthorization();

    /// <summary>
    /// What a manager may see of someone's own week. Their tasks and recurring work stay as they are, with where each came
    /// from as a kind only (who gave it, an issue key, but never an email's summary or a link). Everything else that takes their time,
    /// meetings, private work and constants they show as busy, is merged into plain busy stretches so nothing inside can
    /// be told apart; leave and holidays show without their title; other all-day notes, shoulders, constants in time and
    /// "now" are left out. The report keeps only what concerns visible tasks.
    /// </summary>
    internal static WeekDto Redact(WeekDto week, PlanOutcome outcome, Guid ownerId)
    {
        var inputs = outcome.Inputs;
        // Done work's past blocks stay plain focus time, as before they carried its title.
        bool Private(BlockDto b) => b.Task is { Done: false } t && (!inputs.Tasks.TryGetValue(t.Id, out var item) || item.Private || item.OwnerId != ownerId);
        var busyConstants = outcome.Plan.Constants
            .Where(c => inputs.Constants.TryGetValue(c.ConstantId, out var k) && k.ManagerSees == ConstantVisibility.Busy && k.TeamId is null)
            .Select(c => new Interval(c.Start, c.End)).ToList();
        var visible = new HashSet<Guid>();

        DayDto Day(DayDto d)
        {
            var bounds = new Interval(d.DayStart, d.DayEnd);
            var blocks = d.Blocks.Where(b => !Private(b)).Select(b => b with
            {
                Overlaps = null,
                Task = b.Task is null or { Done: true } ? null : b.Task with { Sources = [.. b.Task.Sources.Select(s => new SourceDto(s.Kind, s.Kind is "person" or "jira" or "github" ? s.Label : null, null))] },
            }).ToList();
            foreach (var b in blocks)
            {
                if (b.Task is { } t) visible.Add(t.Id);
            }

            var busy = IntervalMath.Intersect(IntervalMath.Normalise(
                d.Events.Where(e => e.Kind == CalendarEventKind.Meeting && !e.AllDay).Select(e => new Interval(e.Start, e.End))
                    .Concat(d.Blocks.Where(Private).Select(b => new Interval(b.Start, b.End)))
                    .Concat(busyConstants)), [bounds]);
            var events = busy.Select(i => new EventDto(Guid.CreateVersion7(i.Start), "", i.Start, i.End, false, CalendarEventKind.Meeting, true, MeetingAudience.None, Lateness.LateIsOk, null))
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
