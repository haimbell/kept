using Kept.Api.Cleanup;
using Kept.Api.Planning;
using Kept.Core.Calendar;
using Kept.Core.Notifications;
using Kept.Core.People;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

/// <summary>
/// The morning job for the current org (run by the job runner every minute). When a person's working day has started
/// (their first working period today, in their zone, on a working day, not on leave) and they have no message for
/// that date yet, it brings their plan up to date as opening Today would, compares it with the snapshot of what they
/// last saw (<see cref="MorningDiff"/>) and writes one <see cref="MorningMessage"/>: only the changes, or the first
/// block, or that nothing is planned; with tasks past their deadline, the cleanup line too (Twenty asked first about
/// ticket tasks, see <see cref="CleanupService"/>). It is pushed (or sent as a Slack DM) when the person has Morning on, and Today shows it once.
/// One per person and date (a unique index), so reruns and replicas never send a second.
/// </summary>
public sealed class MorningService(KeptDbContext db, PlanningService planning, PlanEntries entries, NotificationService notifications, CleanupService cleanup,
    TimeProvider clock, ILogger<MorningService> log)
{
    public async Task TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var orgId = db.CurrentOrgId!.Value;
        var people = await db.Users.AsNoTracking()
            .Where(u => u.OrgId == orgId && (u.LockoutEnd == null || u.LockoutEnd < now))
            .Select(u => new { u.Id, u.TimeZone })
            .ToListAsync(ct);
        // Projected, not loaded as entities: a loaded WorkingHours adds the stored periods to its default week.
        var hours = (await db.WorkingHours.AsNoTracking().Select(h => new { h.UserId, h.Periods }).ToListAsync(ct)).ToDictionary(h => h.UserId, h => h.Periods);
        var business = (await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == orgId, ct)).Week();
        var utcDay = DateOnly.FromDateTime(now.UtcDateTime);
        var made = (await db.MorningMessages.AsNoTracking().Where(m => m.Date >= utcDay.AddDays(-1) && m.Date <= utcDay.AddDays(1))
            .Select(m => new { m.UserId, m.Date }).ToListAsync(ct)).Select(m => (m.UserId, m.Date)).ToHashSet();

        foreach (var p in people)
        {
            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(p.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
            var local = TimeZoneInfo.ConvertTime(now, zone);
            var today = DateOnly.FromDateTime(local.DateTime);
            var periods = hours.GetValueOrDefault(p.Id) ?? business;
            if (made.Contains((p.Id, today)) || !DayStarted(periods, local)
                || await db.CalendarEvents.AnyAsync(e => e.UserId == p.Id && e.Kind == CalendarEventKind.Leave && e.Start <= now && e.End > now, ct))
            {
                continue;
            }

            try
            {
                await MakeAsync(p.Id, today, now, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One person's plan failing must not keep everyone else's morning from going out.
                log.LogWarning(e, "Morning message for {User} failed", p.Id);
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>Within today's working time: from the start of the first period to the end of the last.</summary>
    public static bool DayStarted(IReadOnlyCollection<WorkingPeriod> periods, DateTimeOffset local)
    {
        var today = periods.Where(x => x.Day == local.DayOfWeek && x.End > x.Start).ToList();
        if (today.Count == 0)
        {
            return false;
        }

        var time = TimeOnly.FromDateTime(local.DateTime);
        return time >= today.Min(x => x.Start) && time < today.Max(x => x.End);
    }

    private async Task MakeAsync(Guid userId, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        var person = await notifications.PersonAsync(userId, ct);
        // What Twenty already settled is closed (or waits) before the plan is made and the cleanup counted.
        var startOfToday = PlanningCalendar.At(today, TimeOnly.MinValue, person.Zone);
        await cleanup.SettleTicketsAsync(userId, startOfToday, ct);
        // As if they opened Today: the week's plan brought up to date (stable) and saved.
        await planning.PlanAsync(userId, today, ReplanMode.Week, ct);
        var pastDeadline = await cleanup.PastDeadline(userId, startOfToday).CountAsync(ct);
        var current = await entries.ReadAsync(userId, now, ct);
        var snapshot = await db.PlanSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId, ct);
        var changes = MorningDiff.Compute(snapshot?.Entries, current, today, person.Zone);
        var text = new NotificationText(person.Language, person.Zone);
        var (line, title, body) = text.Morning(changes, snapshot?.TakenAt, MorningDiff.First(current, today, person.Zone, now), now);

        db.MorningMessages.Add(new MorningMessage { UserId = userId, Date = today, Text = line, Changed = changes.Count > 0, CreatedAt = now });
        var settings = await notifications.SettingsAsync(userId, ct);
        if (settings.Morning && (await notifications.RouteAsync(userId, settings, ct)).Any)
        {
            db.Notifications.Add(new Notification
            {
                UserId = userId, Type = NotificationType.Morning, Key = $"morning:{today:yyyy-MM-dd}",
                Title = NotificationText.Clip(title, Notification.MaxTitleLength), Body = text.WithCleanup(NotificationText.Clip(body, Notification.MaxBodyLength), pastDeadline),
                Url = "/today", At = now, CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
        // What they were just told is now what they last saw.
        await entries.TakeSnapshotAsync(userId, ct, current);
    }
}
