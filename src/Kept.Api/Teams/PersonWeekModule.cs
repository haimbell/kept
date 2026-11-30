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
/// kind: assigned (work the viewer gave them, by name), busy (everything else: their own tasks, meetings, constants
/// they chose to show as busy), off (leave and holidays, never the reason) or free.
/// </summary>
public sealed record ManagerItemDto(string Kind, DateTimeOffset Start, DateTimeOffset End, string? Title, Guid? TaskId);

/// <summary>Room kept for a constant that day. No id and no time: only the name when its owner chose to show it, and how much room.</summary>
public sealed record KnownRoomDto(string? Name, int Minutes, bool SetByManager);

public sealed record ManagerDayDto(
    DateOnly Date, DateTimeOffset DayStart, DateTimeOffset DayEnd, IReadOnlyList<SpanDto> WorkingHours,
    IReadOnlyList<ManagerItemDto> Items, IReadOnlyList<KnownRoomDto> Constants, DayLoadDto Load);

public sealed record PeriodDto(DayOfWeek Day, TimeOnly Start, TimeOnly End);

public sealed record PersonHeaderDto(Guid Id, string Name, string? JobRole, IReadOnlyList<PeriodDto> WorkingHours, ConnectedDto Connected, IReadOnlyList<TeamNameDto> Teams);

public sealed record PersonWeekDto(PersonHeaderDto Person, DateOnly WeekStart, string TimeZone, IReadOnlyList<ManagerDayDto> Days, int KnownRoomMinutes, LoadSummaryDto Load);

/// <summary>
/// GET /api/people/{id}/week?start=: one person's week as their manager sees it (Person screen). Built from the same
/// plan as their own week, but never with the titles of their own work or calendar, and constants only as known room.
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
                [.. periods.OrderBy(p => ((int)p.Day + 6) % 7).ThenBy(p => p.Start).Select(p => new PeriodDto(p.Day, p.Start, p.End))], connected, teams);

            return Results.Ok(new PersonWeekDto(header, outcome.Inputs.WeekStart, user.TimeZone, days,
                days.Sum(d => d.Constants.Sum(c => c.Minutes)), ManagerReports.Summary(load, TeamLoadService.Range(load, label))));
        }).RequireAuthorization();

    /// <summary>
    /// The manager's day. Busy time is merged into plain stretches so nothing inside it (a constant shown as busy, the
    /// edges of someone's own tasks) can be told apart. Room kept for named and unnamed constants is not placed in
    /// time at all: it stays inside free time and is listed as minutes.
    /// </summary>
    internal static ManagerDayDto Day(PlanOutcome outcome, PlanDay day, Guid viewerId, Core.Load.DayLoad load)
    {
        var (inputs, plan) = (outcome.Inputs, outcome.Plan);
        var bounds = day.Bounds;
        List<Interval> Clip(IEnumerable<Interval> spans) => IntervalMath.Intersect(spans, [bounds]);

        var assigned = plan.Blocks
            .Where(b => b.TaskId is { } t && inputs.Tasks.TryGetValue(t, out var task) && task.CreatedById == viewerId && task.OwnerId != viewerId && b.At.Overlaps(bounds))
            .Select(b => (At: b.At.Intersect(bounds)!.Value, Task: inputs.Tasks[b.TaskId!.Value]))
            .ToList();
        var off = Clip(inputs.Events.Where(e => e.Kind != CalendarEventKind.Meeting).Select(e => new Interval(e.Start, e.End)));
        var busyRaw = plan.Blocks.Select(b => b.At)
            .Concat(inputs.Events.Where(e => e.Kind == CalendarEventKind.Meeting && !e.AllDay).Select(e => new Interval(e.Start, e.End)))
            .Concat(plan.Constants.Where(c => inputs.Constants.TryGetValue(c.ConstantId, out var k) && k.ManagerSees == ConstantVisibility.Busy && k.TeamId is null)
                .Select(c => new Interval(c.Start, c.End)));
        var busy = IntervalMath.Subtract(Clip(busyRaw), assigned.Select(a => a.At).Concat(off));
        var working = Clip(inputs.Working);
        var free = IntervalMath.Subtract(working, busy.Concat(assigned.Select(a => a.At)).Concat(off)).Where(f => f.Minutes >= 15);

        var items = assigned.Select(a => new ManagerItemDto("assigned", a.At.Start, a.At.End, a.Task.Title, a.Task.Id))
            .Concat(busy.Select(b => new ManagerItemDto("busy", b.Start, b.End, null, null)))
            .Concat(off.Select(o => new ManagerItemDto("off", o.Start, o.End, null, null)))
            .Concat(free.Select(f => new ManagerItemDto("free", f.Start, f.End, null, null)))
            .OrderBy(i => i.Start).ThenBy(i => i.End)
            .ToList();

        var room = plan.Constants
            .Where(c => c.Start >= bounds.Start && c.Start < bounds.End && inputs.Constants.TryGetValue(c.ConstantId, out var k) && (k.ManagerSees != ConstantVisibility.Busy || k.TeamId is not null))
            .Select(c =>
            {
                var k = inputs.Constants[c.ConstantId];
                return new KnownRoomDto(k.ManagerSees == ConstantVisibility.Name || k.TeamId is not null ? k.Name : null, c.Minutes, k.TeamId is not null);
            })
            // Order by what is shown, so nothing about when or in which order the constants fall leaks through.
            .OrderBy(r => r.SetByManager).ThenBy(r => r.Name ?? "").ThenBy(r => r.Minutes)
            .ToList();

        return new ManagerDayDto(day.Date, day.Start, day.End, [.. working.Select(w => new SpanDto(w.Start, w.End))], items, room, ManagerReports.Day(load));
    }
}
