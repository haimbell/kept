using Kept.Api.Planning;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Load;
using Kept.Core.People;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>One person's load over consecutive weeks (oldest first) against the range that applies to them.</summary>
public sealed record PersonLoad(
    Guid UserId, string Name, string? JobRole, string TimeZone, int WeeklyWorkingMinutes,
    IReadOnlyList<WeekLoad> Weeks, LoadRange? Range, LoadTarget? RangeSource, LoadStanding Standing)
{
    public WeekLoad Current => Weeks[^1];
}

/// <summary>Whether someone connected their own mailbox and calendar. Only the fact, never what Kept read.</summary>
public sealed record ConnectedDto(bool Mailbox, bool Calendar);

/// <summary>
/// Whether Kept's pushes can reach someone: on a device that works (reachable), no browser or phone turned on yet
/// (noDevice), or every device's recent pushes failing (failing). Only the fact, never what was sent.
/// </summary>
public enum PushReach
{
    Reachable = 0,
    NoDevice = 1,
    Failing = 2,
}

/// <summary>
/// Load for the manager screens, computed from what is stored (ScheduledBlocks, CalendarEvents, TimeEntries) with
/// <see cref="LoadCalculator"/>, against <see cref="LoadTargets.Resolve"/>. Constants only shrink available time;
/// their names and times never leave this class.
/// </summary>
public sealed class TeamLoadService(KeptDbContext db, PlanningService planning, TimeProvider clock)
{
    /// <summary>How many weeks back the standing ("over · 3 weeks") looks.</summary>
    public const int StandingWeeks = 6;

    /// <summary>
    /// Load for each person for <paramref name="weeks"/> weeks ending with the week of <paramref name="lastWeek"/>, weeks
    /// starting on <paramref name="first"/> (the viewer's, so a team's rows line up). When that week holds a person's
    /// today, their plan is brought up to date first (as their own Today does), so the numbers match what they see.
    /// </summary>
    public async Task<List<PersonLoad>> LoadAsync(IReadOnlyList<Guid> userIds, DateOnly lastWeek, DayOfWeek first, int weeks, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var last = PlanningCalendar.WeekStart(lastWeek, first);
        var earliest = last.AddDays(-7 * (weeks - 1));

        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.JobRole, u.TimeZone, u.OrgId }).ToListAsync(ct);
        if (people.Count == 0)
        {
            return [];
        }

        foreach (var p in people)
        {
            var zone = Zone(p.TimeZone);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            if (Holds(last, today))
            {
                await planning.PlanAsync(p.Id, today, ReplanMode.Week, ct);
            }
        }

        // Pad by a day each side so every time zone's local week is covered.
        var from = earliest.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-1);
        var to = last.AddDays(8).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var (start, end) = (new DateTimeOffset(from), new DateTimeOffset(to));

        var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == people.Select(p => p.OrgId).First(), ct);
        var hours = (await db.WorkingHours.AsNoTracking().Where(h => userIds.Contains(h.UserId)).Select(h => new { h.UserId, h.Periods }).ToListAsync(ct))
            .ToDictionary(h => h.UserId, h => h.Periods);
        var membership = await db.TeamMembers.AsNoTracking().Where(m => userIds.Contains(m.UserId)).ToListAsync(ct);
        var teamIds = membership.Select(m => m.TeamId).Distinct().ToList();
        var constants = await db.Constants.AsNoTracking()
            .Where(c => (c.OwnerId != null && userIds.Contains(c.OwnerId.Value)) || (c.TeamId != null && teamIds.Contains(c.TeamId.Value)))
            .ToListAsync(ct);
        var events = await db.CalendarEvents.AsNoTracking().Where(e => userIds.Contains(e.UserId) && e.End > start && e.Start < end)
            .Select(e => new { e.UserId, e.Start, e.End, e.Kind }).ToListAsync(ct);
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => userIds.Contains(b.UserId) && b.End > start && b.Start < end)
            .Select(b => new { b.UserId, b.Start, b.End }).ToListAsync(ct);
        var entries = await db.TimeEntries.AsNoTracking().Where(e => userIds.Contains(e.UserId) && (e.End == null || e.End > start) && e.Start < end)
            .Select(e => new { e.UserId, e.Start, e.End }).ToListAsync(ct);
        var targets = await db.LoadTargets.AsNoTracking().ToListAsync(ct);

        var result = new List<PersonLoad>();
        foreach (var p in people.OrderBy(p => p.DisplayName))
        {
            var zone = Zone(p.TimeZone);
            var periods = hours.GetValueOrDefault(p.Id) ?? org.Week();
            var myTeams = membership.Where(m => m.UserId == p.Id).Select(m => m.TeamId).ToList();
            var days = PlanningCalendar.Days(earliest, 7 * weeks, zone);
            var working = PlanningCalendar.Working(periods, days, zone);
            var mine = constants.Where(c => c.OwnerId == p.Id || (c.TeamId is { } t && myTeams.Contains(t)));
            var input = new LoadInput
            {
                Days = days,
                Working = working,
                Constants = PlanningCalendar.Constants(mine, days, working, zone),
                Events = [.. events.Where(e => e.UserId == p.Id).Select(e => new LoadEvent(e.Start, e.End, e.Kind))],
                Blocks = [.. blocks.Where(b => b.UserId == p.Id).Select(b => new Interval(b.Start, b.End))],
                TimeEntries = [.. entries.Where(e => e.UserId == p.Id).Select(e => (e.Start, e.End))],
                Now = now,
            };
            var all = LoadCalculator.Days(input);
            var weekLoads = Enumerable.Range(0, weeks).Select(w => new WeekLoad(earliest.AddDays(7 * w), all.Skip(7 * w).Take(7).ToList())).ToList();

            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            LoadRange? RangeOn(DateOnly weekStart) =>
                LoadTargets.Resolve(targets, p.Id, p.JobRole, myTeams, Holds(weekStart, today) ? today : weekStart);
            var statuses = weekLoads.Select(w => LoadCalculator.Classify(w, RangeOn(w.WeekStart))).Reverse().ToList();
            var range = RangeOn(last);
            var weeklyWorking = PlanningCalendar.Working(periods, PlanningCalendar.Days(last, 7, zone), zone).Sum(i => i.Minutes);
            result.Add(new PersonLoad(p.Id, p.DisplayName, p.JobRole, p.TimeZone, weeklyWorking, weekLoads, range,
                range is null ? null : targets.Single(t => t.Id == range.TargetId), LoadCalculator.Standing(statuses)));
        }

        return result;
    }

    /// <summary>Whether the week starting <paramref name="weekStart"/> holds <paramref name="date"/>.</summary>
    public static bool Holds(DateOnly weekStart, DateOnly date) => date >= weekStart && date < weekStart.AddDays(7);

    public async Task<Dictionary<Guid, ConnectedDto>> ConnectionsAsync(IReadOnlyList<Guid> userIds, CancellationToken ct)
    {
        var rows = await db.Connections.AsNoTracking()
            .Where(c => c.Scope == ConnectionScope.User && c.UserId != null && userIds.Contains(c.UserId.Value) && c.Status == ConnectionStatus.Active)
            .Select(c => new { UserId = c.UserId!.Value, c.Provider }).ToListAsync(ct);
        return userIds.ToDictionary(id => id, id =>
        {
            var providers = rows.Where(r => r.UserId == id).Select(r => r.Provider.ToLowerInvariant()).ToList();
            return new ConnectedDto(providers.Any(IsMailbox), providers.Any(IsCalendar));
        });
    }

    /// <summary>A device counts as failing after this many failed deliveries in a row; one or two can be a push service's hiccup.</summary>
    public const int FailingAfter = 3;

    /// <summary>Each person's <see cref="PushReach"/>, from their devices and the delivery outcomes NotificationService records.</summary>
    public async Task<Dictionary<Guid, PushReach>> ReachAsync(IReadOnlyList<Guid> userIds, CancellationToken ct)
    {
        var devices = await db.PushDevices.AsNoTracking().Where(d => userIds.Contains(d.UserId)).Select(d => new { d.UserId, d.Failures }).ToListAsync(ct);
        return userIds.ToDictionary(id => id, id => devices.Where(d => d.UserId == id).ToList() switch
        {
            [] => PushReach.NoDevice,
            var mine when mine.All(d => d.Failures >= FailingAfter) => PushReach.Failing,
            _ => PushReach.Reachable,
        });
    }

    /// <summary>Provider names belong to the connectors slice; these cover the ones it is expected to use.</summary>
    internal static bool IsMailbox(string provider) =>
        provider is "gmail" or "google" or "microsoft" or "outlook" or "office365" or "exchange" or "imap" || provider.Contains("mail");

    internal static bool IsCalendar(string provider) =>
        provider is "google" or "microsoft" or "outlook" or "office365" or "caldav" or "ical" || provider.Contains("calendar");

    /// <summary>How a range's source reads: the org, team or person name, or the role.</summary>
    public async Task<Func<LoadTarget, string>> LabelsAsync(Guid orgId, CancellationToken ct)
    {
        var org = await db.Organisations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.Name).SingleAsync(ct);
        var teams = await db.Teams.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var personIds = await db.LoadTargets.Where(t => t.UserId != null).Select(t => t.UserId!.Value).ToListAsync(ct);
        var people = await db.Users.AsNoTracking().Where(u => personIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return t => t.Scope switch
        {
            LoadTargetScope.Team => teams.GetValueOrDefault(t.TeamId!.Value, ""),
            LoadTargetScope.Role => t.Role ?? "",
            LoadTargetScope.Person => people.GetValueOrDefault(t.UserId!.Value, ""),
            _ => org,
        };
    }

    public static TimeZoneInfo Zone(string id) => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;

    public static RangeDto? Range(PersonLoad load, Func<LoadTarget, string> label) =>
        load.Range is { } r && load.RangeSource is { } source ? new RangeDto(r.MinPercent, r.MaxPercent, r.From, label(source), source.Until) : null;
}
