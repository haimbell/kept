using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Calendar;
using Kept.Core.People;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// kind: task (their open work by name, whatever it came from; FromYou when the viewer gave it), busy (meetings, which
/// hold other people's time, private work and constants they chose to show as busy), off (leave and holidays, never
/// the reason) or free.
/// </summary>
public sealed record ManagerItemDto(string Kind, DateTimeOffset Start, DateTimeOffset End, string? Title, Guid? TaskId, bool FromYou = false);

/// <summary>Room kept for a constant that day. No id and no time: only the name when its owner chose to show it, and how much room.</summary>
public sealed record KnownRoomDto(string? Name, int Minutes, bool SetByManager);

public sealed record ManagerDayDto(
    DateOnly Date, DateTimeOffset DayStart, DateTimeOffset DayEnd, IReadOnlyList<SpanDto> WorkingHours,
    IReadOnlyList<ManagerItemDto> Items, IReadOnlyList<KnownRoomDto> Constants, DayLoadDto Load);

public sealed record PeriodDto(DayOfWeek Day, TimeOnly Start, TimeOnly End);

/// <param name="Country">The country they work from (for their public holidays); null: their time zone doesn't say.</param>
public sealed record PersonHeaderDto(Guid Id, string Name, string? JobRole, IReadOnlyList<PeriodDto> WorkingHours, ConnectedDto Connected, IReadOnlyList<TeamNameDto> Teams,
    string? Country = null);

public sealed record PersonWeekDto(PersonHeaderDto Person, DateOnly WeekStart, string TimeZone, IReadOnlyList<ManagerDayDto> Days, int KnownRoomMinutes, LoadSummaryDto Load);

/// <summary>
/// GET /api/people/{id}/week?start=: one person's week as their manager sees it (Person screen). Built from the same
/// plan as their own week: their tasks by name (Kept is where work is prioritised, whatever it came from), never their
/// meetings or private work, and constants only as known room.
/// </summary>
public sealed class PersonWeekModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/people/{id:guid}/week", async (Guid id, DateOnly? start, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TeamLoadService loads, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanSeePersonAsync(db, id, ct))
            {
                return await db.Users.AnyAsync(u => u.Id == id && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound();
            }

            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, ct);
            var zone = TeamLoadService.Zone(user.TimeZone);
            var date = start ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
            var outcome = await planning.PlanAsync(id, date, ReplanMode.Week, ct);
            var load = (await loads.LoadAsync([id], outcome.Inputs.WeekStart, outcome.Inputs.WeekStart.DayOfWeek, TeamLoadService.StandingWeeks, ct)).Single();
            var label = await loads.LabelsAsync(me.OrgId, ct);

            var days = outcome.Inputs.Days.Select(d => Day(outcome, d, me.Id, load.Current.Days.Single(x => x.Date == d.Date))).ToList();
            var periods = (await db.WorkingHours.AsNoTracking().Where(h => h.UserId == id).Select(h => h.Periods).SingleOrDefaultAsync(ct))
                          ?? outcome.Inputs.Org.Week();
            var teams = await db.Teams.AsNoTracking().Where(t => t.Members.Any(m => m.UserId == id)).OrderBy(t => t.Name)
                .Select(t => new TeamNameDto(t.Id, t.Name)).ToListAsync(ct);
            var connected = (await loads.ConnectionsAsync([id], ct))[id];
            var header = new PersonHeaderDto(user.Id, user.DisplayName, user.JobRole,
                [.. periods.OrderBy(p => ((int)p.Day + 6) % 7).ThenBy(p => p.Start).Select(p => new PeriodDto(p.Day, p.Start, p.End))], connected, teams,
                Holidays.HolidayService.CountryOf(user));

            return Results.Ok(new PersonWeekDto(header, outcome.Inputs.WeekStart, user.TimeZone, days,
                days.Sum(d => d.Constants.Sum(c => c.Minutes)), ManagerReports.Summary(load, TeamLoadService.Range(load, label))));
        }).RequireAuthorization();

    /// <summary>
    /// The manager's day. Busy time is merged into plain stretches so nothing inside it (a constant shown as busy, a
    /// meeting, private work) can be told apart. Room kept for named and unnamed constants is not placed in
    /// time at all: it stays inside free time and is listed as minutes.
    /// </summary>
    internal static ManagerDayDto Day(PlanOutcome outcome, PlanDay day, Guid viewerId, Core.Load.DayLoad load)
    {
        var (inputs, plan) = (outcome.Inputs, outcome.Plan);
        var bounds = day.Bounds;
        List<Interval> Clip(IEnumerable<Interval> spans) => IntervalMath.Intersect(spans, [bounds]);

        var assigned = plan.Blocks
            .Where(b => b.TaskId is { } t && inputs.Tasks.TryGetValue(t, out var task) && task.OwnerId != viewerId && !task.Private && b.At.Overlaps(bounds))
            .Select(b => (At: b.At.Intersect(bounds)!.Value, Task: inputs.Tasks[b.TaskId!.Value]))
            .ToList();
        var off = Clip(inputs.Events.Where(e => e.Kind.IsOff()).Select(e => new Interval(e.Start, e.End)));
        var busyRaw = plan.Blocks.Select(b => b.At)
            .Concat(inputs.Events.Where(e => e.Kind == CalendarEventKind.Meeting && !e.AllDay).Select(e => new Interval(e.Start, e.End)))
            .Concat(plan.Constants.Where(c => inputs.Constants.TryGetValue(c.ConstantId, out var k) && k.ManagerSees == ConstantVisibility.Busy && k.TeamId is null)
                .Select(c => new Interval(c.Start, c.End)));
        var busy = IntervalMath.Subtract(Clip(busyRaw), assigned.Select(a => a.At).Concat(off));
        var working = Clip(inputs.Working);
        var free = IntervalMath.Subtract(working, busy.Concat(assigned.Select(a => a.At)).Concat(off)).Where(f => f.Minutes >= 15);

        var items = assigned.Select(a => new ManagerItemDto("task", a.At.Start, a.At.End, a.Task.Title, a.Task.Id, a.Task.CreatedById == viewerId))
            .Concat(busy.Select(b => new ManagerItemDto("busy", b.Start, b.End, null, null)))
            .Concat(off.Select(o => new ManagerItemDto("off", o.Start, o.End, null, null)))
            .Concat(free.Select(f => new ManagerItemDto("free", f.Start, f.End, null, null)))
            .OrderBy(i => i.Start).ThenBy(i => i.End)
            .ToList();

        return new ManagerDayDto(day.Date, day.Start, day.End, [.. working.Select(w => new SpanDto(w.Start, w.End))], items, Rooms(outcome, day), ManagerReports.Day(load));
    }

    /// <summary>
    /// Room kept for constants that day, as their owner lets a manager see it: named, unnamed (shown-as-busy ones are busy
    /// time instead). Never placed in time, and ordered by what is shown, so nothing about when or in which order they fall leaks.
    /// </summary>
    internal static List<KnownRoomDto> Rooms(PlanOutcome outcome, PlanDay day)
    {
        var (inputs, bounds) = (outcome.Inputs, day.Bounds);
        return outcome.Plan.Constants
            .Where(c => c.Start >= bounds.Start && c.Start < bounds.End && inputs.Constants.TryGetValue(c.ConstantId, out var k) && (k.ManagerSees != ConstantVisibility.Busy || k.TeamId is not null))
            .Select(c =>
            {
                var k = inputs.Constants[c.ConstantId];
                return new KnownRoomDto(k.ManagerSees == ConstantVisibility.Name || k.TeamId is not null ? k.Name : null, c.Minutes, k.TeamId is not null);
            })
            .OrderBy(r => r.SetByManager).ThenBy(r => r.Name ?? "").ThenBy(r => r.Minutes)
            .ToList();
    }
}
