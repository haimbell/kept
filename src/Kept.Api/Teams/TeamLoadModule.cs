using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// One row of the Team table: load per day and for the week against the range, moves past the window, slips,
/// connections and whether Kept's pushes reach them.
/// </summary>
public sealed record MemberLoadDto(
    Guid UserId, string Name, string? JobRole, bool PartTime, LoadSummaryDto Load, IReadOnlyList<DayLoadDto> Days,
    int PastWindow, int SilentSlips, ConnectedDto Connected, PushReach Push);

/// <summary>An unassigned mission. pastHalfWindow: nobody claimed it by half its window, so Kept suggests someone.</summary>
public sealed record MissionDto(Guid Id, string Title, DateTimeOffset CreatedAt, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, bool PastHalfWindow, string? Source);

public sealed record TeamStatsDto(int UnassignedThisWeek, int UnassignedLastWeek, int MovedPastWindow, int SilentSlips, ClientEmailsDto? ClientEmails);

public sealed record TeamLoadDto(
    TeamNameDto Team, IReadOnlyList<TeamNameDto> Teams, DateOnly WeekStart, IReadOnlyList<DateOnly> Days,
    IReadOnlyList<MemberLoadDto> Members, TeamStatsDto Stats, IReadOnlyList<MovedDto> Moved, IReadOnlyList<MissionDto> Unassigned);

/// <summary>
/// GET /api/teams/{id}/load?start=: the Team screen. Managers get their own teams only; admins any team in the org;
/// members nothing. Titles of people's own work never appear here, only load numbers.
/// </summary>
public sealed class TeamLoadModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/teams/{id:guid}/load", async (Guid id, DateOnly? start, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            TeamLoadService loads, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager)
            {
                return Results.Forbid();
            }

            var team = await me.ManagedTeams(db).AsNoTracking().Include(t => t.Members).SingleOrDefaultAsync(t => t.Id == id, ct);
            if (team is null)
            {
                return await db.Teams.AnyAsync(t => t.Id == id, ct) ? Results.Forbid() : Results.NotFound();
            }

            var now = clock.GetUtcNow();
            // The manager's weeks: one grid, so everyone's row runs on the same days.
            var first = await db.FirstDayAsync(me.Id, ct);
            var weekStart = PlanningCalendar.WeekStart(start ?? me.Today(clock), first);
            var from = PlanningCalendar.At(weekStart, TimeOnly.MinValue, me.TimeZone);
            var to = PlanningCalendar.At(weekStart.AddDays(7), TimeOnly.MinValue, me.TimeZone);
            var memberIds = team.Members.Select(m => m.UserId).ToList();

            var people = memberIds.Count == 0 ? [] : await loads.LoadAsync(memberIds, weekStart, first, TeamLoadService.StandingWeeks, ct);
            var label = await loads.LabelsAsync(me.OrgId, ct);
            var connected = await loads.ConnectionsAsync(memberIds, ct);
            var reach = await loads.ReachAsync(memberIds, ct);
            var moved = await ManagerReports.MovedPastWindowAsync(db, memberIds, from, to, ct);
            var slips = await ManagerReports.SilentSlipsAsync(db, memberIds, from, to, now, ct);
            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == me.OrgId, ct);
            var fullWeek = PlanningCalendar.Working(org.Week(), PlanningCalendar.Days(weekStart, 7, me.TimeZone), me.TimeZone).Sum(i => i.Minutes);

            var members = people.Select(p => new MemberLoadDto(
                p.UserId, p.Name, p.JobRole, fullWeek > 0 && p.WeeklyWorkingMinutes < fullWeek * 0.9,
                ManagerReports.Summary(p, TeamLoadService.Range(p, label)),
                [.. p.Current.Days.Select(ManagerReports.Day)],
                moved.Count(m => m.UserId == p.UserId), slips.GetValueOrDefault(p.UserId),
                connected.GetValueOrDefault(p.UserId) ?? new ConnectedDto(false, false), reach.GetValueOrDefault(p.UserId, PushReach.NoDevice))).ToList();

            // Show the days anyone works (Mon–Fri for most teams, Sun–Thu for some).
            var days = Enumerable.Range(0, 7).Select(i => weekStart.AddDays(i))
                .Where(d => people.Any(p => p.Current.Days.Any(x => x.Date == d && x.WorkingMinutes > 0)) || (people.Count == 0 && d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)))
                .ToList();

            var missions = await MissionsAsync(db, now, ct);
            var lastFrom = from.AddDays(-7);
            var unassignedThis = await db.WorkItems.CountAsync(i => i.CreatedAt >= from && i.CreatedAt < to && (i.OwnerId == null || db.PlanEvents.Any(e => e.Kind == PlanEventKind.Claimed && e.WorkItemId == i.Id)), ct);
            var unassignedLast = await db.WorkItems.CountAsync(i => i.CreatedAt >= lastFrom && i.CreatedAt < from && (i.OwnerId == null || db.PlanEvents.Any(e => e.Kind == PlanEventKind.Claimed && e.WorkItemId == i.Id)), ct);
            var stats = new TeamStatsDto(unassignedThis, unassignedLast, moved.Count, slips.Values.Sum(),
                await ManagerReports.ClientEmailsAsync(db, memberIds, from, to, now, ct));

            var teams = await me.ManagedTeams(db).OrderBy(t => t.Name).Select(t => new TeamNameDto(t.Id, t.Name)).ToListAsync(ct);
            return Results.Ok(new TeamLoadDto(new TeamNameDto(team.Id, team.Name), teams, weekStart, days, members, stats, moved, missions));
        }).RequireAuthorization();

    /// <summary>Open missions nobody owns. Anyone eligible in the org may claim them, so every manager sees them all.</summary>
    internal static async Task<List<MissionDto>> MissionsAsync(KeptDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var open = await db.WorkItems.AsNoTracking().Where(i => i.OwnerId == null && i.Status == WorkStatus.Open)
            .OrderBy(i => (i.TargetAt ?? i.DeadlineAt) == null).ThenBy(i => i.TargetAt ?? i.DeadlineAt).ThenBy(i => i.CreatedAt).Take(50).ToListAsync(ct);
        var triggerIds = open.Where(i => i.TriggerEventId != null).Select(i => i.TriggerEventId!.Value).ToList();
        var triggers = await db.TriggerEvents.AsNoTracking().Where(t => triggerIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Source, ct);
        return [.. open.Select(i => new MissionDto(i.Id, i.Title, i.CreatedAt, i.TargetAt, i.DeadlineAt, PastHalfWindow(i, now),
            i.TriggerEventId is { } t && triggers.TryGetValue(t, out var source) ? TriggerSources.ChipKind(source) : null))];
    }

    /// <summary>The claim rule: first to claim wins; once half the window has gone unclaimed, Kept suggests the least loaded.</summary>
    public static bool PastHalfWindow(WorkItem item, DateTimeOffset now) =>
        (item.TargetAt ?? item.DeadlineAt) is { } end && now >= item.CreatedAt + ((end - item.CreatedAt) / 2);
}
