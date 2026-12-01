using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Calendar;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// One stretch away: leave and holidays merged, so neither the reason nor how many entries made it up shows. from and
/// to are the first and last local dates (inclusive); wholeDays is false when it starts or ends during a day.
/// </summary>
public sealed record TimeOffDto(DateOnly From, DateOnly To, DateTimeOffset Start, DateTimeOffset End, bool WholeDays);

public sealed record PersonTimeOffDto(DateOnly From, DateOnly To, string TimeZone, IReadOnlyList<TimeOffDto> Periods);

/// <summary>
/// GET /api/people/{id}/time-off: their leave and holidays from 3 months back to 6 months ahead, as dates only (Person
/// screen). Same access as their week; never a title, an id or anything else from the calendar event.
/// </summary>
public sealed class PersonTimeOffModule : IEndpointModule
{
    public const int MonthsBack = 3;
    public const int MonthsAhead = 6;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/people/{id:guid}/time-off", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanSeePersonAsync(db, id, ct))
            {
                return await db.Users.AnyAsync(u => u.Id == id && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound();
            }

            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, ct);
            var zone = TeamLoadService.Zone(user.TimeZone);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
            var (first, last) = (today.AddMonths(-MonthsBack), today.AddMonths(MonthsAhead));
            var (from, to) = (PlanningCalendar.At(first, TimeOnly.MinValue, zone), PlanningCalendar.At(last.AddDays(1), TimeOnly.MinValue, zone));

            // Only the times leave the database: the title and the rest of the event stay there.
            var spans = await db.CalendarEvents.AsNoTracking()
                .Where(e => e.UserId == id && (e.Kind == CalendarEventKind.Leave || e.Kind == CalendarEventKind.Holiday) && e.Start < to && e.End > from)
                .Select(e => new { e.Start, e.End })
                .ToListAsync(ct);

            var periods = IntervalMath.Normalise(spans.Select(s => new Interval(s.Start, s.End))).Select(i =>
            {
                var (start, end) = (TimeZoneInfo.ConvertTime(i.Start, zone), TimeZoneInfo.ConvertTime(i.End, zone));
                var endsAtMidnight = end.TimeOfDay == TimeSpan.Zero;
                var lastDay = DateOnly.FromDateTime(end.DateTime).AddDays(endsAtMidnight ? -1 : 0);
                return new TimeOffDto(DateOnly.FromDateTime(start.DateTime), lastDay, i.Start, i.End, start.TimeOfDay == TimeSpan.Zero && endsAtMidnight);
            }).ToList();

            return Results.Ok(new PersonTimeOffDto(first, last, user.TimeZone, periods));
        }).RequireAuthorization();
}
