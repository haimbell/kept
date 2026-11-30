using Kept.Api.Attention;
using Kept.Api.Notifications;
using Kept.Api.Platform;
using Kept.Core.Alerts;
using Kept.Core.Notifications;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Acceptance;

/// <summary>One task waiting for the person's reply, as the reminder rule sees it.</summary>
/// <param name="Since">When it started waiting (its first push went out then).</param>
public sealed record WaitingClock(Guid Task, DateTimeOffset Since, DateTimeOffset? LastReminded)
{
    /// <summary>When the person was last told about it: the last reminder, else its first push.</summary>
    public DateTimeOffset LastNotice => LastReminded ?? Since;
}

public enum ReminderReason
{
    /// <summary>The level's interval passed since the last reminder.</summary>
    Interval = 0,

    /// <summary>One of the person's blocks just ended: a natural pause.</summary>
    BlockEnd = 1,
}

/// <summary>
/// Reminders about tasks waiting for the person's reply (run by the notify job for each person it can reach). Not a
/// push per task: one bundled, gently worded push ("A few things are waiting for you"), repeated every X (their
/// level's interval) and, when the level says so, when one of their blocks ends. Never more often than every
/// <see cref="MinGap"/>, only while they are working and not on leave, and each replaces the last on their screen.
/// Tasks with an Act now (urgent) are left out: Act now already interrupts for them. When the level says so it also
/// goes as a Slack DM. Each reminder is counted on the task's <see cref="TaskAcceptance"/> for the manager's view.
/// </summary>
public sealed class AcceptanceReminders(KeptDbContext db, AcceptanceService acceptance)
{
    /// <summary>The shortest time between two reminders, and between a task's first push and its first reminder.</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromMinutes(15);

    /// <summary>A block that ended within this long counts as "just ended".</summary>
    public static readonly TimeSpan BlockEndWindow = TimeSpan.FromMinutes(10);

    public const string KeyPrefix = "remind:";

    /// <summary>
    /// Whether to remind now, and why. Pure, so the rule is tested on its own. Something must have waited at least
    /// <see cref="MinGap"/> since the person last heard of it; then the interval since the last reminder (or since the
    /// oldest task started waiting) must have passed, or, when the level reminds at block end, a block must have
    /// ended since the last reminder.
    /// </summary>
    public static ReminderReason? Due(ReminderLevel level, IReadOnlyList<WaitingClock> waiting, DateTimeOffset? lastReminder, DateTimeOffset? blockEnded, DateTimeOffset now)
    {
        if (waiting.Count == 0 || !waiting.Any(w => w.LastNotice <= now - MinGap) || lastReminder > now - MinGap)
        {
            return null;
        }

        var anchor = lastReminder ?? waiting.Min(w => w.Since);
        if (anchor + TimeSpan.FromMinutes(Math.Max(ReminderLevel.MinIntervalMinutes, level.IntervalMinutes)) <= now)
        {
            return ReminderReason.Interval;
        }

        return level.AtBlockEnd && blockEnded is { } ended && ended <= now && ended > now - BlockEndWindow && (lastReminder is null || ended > lastReminder)
            && waiting.Any(w => w.LastNotice <= ended)
            ? ReminderReason.BlockEnd : null;
    }

    /// <summary>
    /// One pass for one person: starts the waiting record of each task given to them (so its clock and the manager's
    /// view begin), then queues the bundled reminder when it is due. <paramref name="working"/>: inside their working
    /// hours and not on leave. Returns the queued reminder, or null.
    /// </summary>
    public async Task<Notification?> TickAsync(NotifyPerson person, bool working, DateTimeOffset now, CancellationToken ct)
    {
        var me = new Actor(person.Id, db.CurrentOrgId!.Value, person.ZoneId, IsManager: false, IsAdmin: false);
        var waiting = await AttentionItems.ToAccept(db, me).AsNoTracking()
            // Urgent work already interrupts as Act now; it isn't nagged about twice.
            .Where(i => !db.Alerts.Any(a => a.WorkItemId == i.Id && a.UserId == person.Id && a.Level == AlertLevel.ActNow))
            .OrderBy(i => i.CreatedAt).Take(50)
            .Select(i => new { i.Id, i.Title, From = db.Users.Where(u => u.Id == i.CreatedById).Select(u => u.DisplayName).FirstOrDefault() })
            .ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return null;
        }

        var rows = new List<TaskAcceptance>();
        foreach (var w in waiting)
        {
            rows.Add(await acceptance.TrackAsync(person.Id, w.Id, now, ct));
        }

        await db.SaveChangesAsync(ct);
        if (!working)
        {
            return null;
        }

        var level = await ReminderLevels.ForAsync(db, person.Id, ct);
        var lastReminder = await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == person.Id && n.Key.StartsWith(KeyPrefix) && n.Outcome != NotificationOutcome.Off)
            .MaxAsync(n => (DateTimeOffset?)n.CreatedAt, ct);
        var blockEnded = level.AtBlockEnd
            ? await db.ScheduledBlocks.AsNoTracking().Where(b => b.UserId == person.Id && b.End <= now && b.End > now - BlockEndWindow).MaxAsync(b => (DateTimeOffset?)b.End, ct)
            : null;
        if (Due(level, [.. rows.Select(r => new WaitingClock(r.WorkItemId, r.WaitingSince, r.LastRemindedAt))], lastReminder, blockEnded, now) is null)
        {
            return null;
        }

        // Replace, don't stack: a reminder still waiting in the outbox gives way to this one.
        await db.Notifications.Where(n => n.UserId == person.Id && n.Key.StartsWith(KeyPrefix) && n.Outcome == NotificationOutcome.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Outcome, NotificationOutcome.Stale).SetProperty(n => n.SentAt, now), ct);

        var text = new NotificationText(person.Language, person.Zone);
        var stamp = now.UtcDateTime.ToString("yyyyMMddHHmm", System.Globalization.CultureInfo.InvariantCulture);
        var one = waiting.Count == 1 ? waiting[0] : null;
        var reminder = new Notification
        {
            UserId = person.Id,
            Type = NotificationType.NeedsYou,
            Key = one is null ? $"{KeyPrefix}{stamp}" : $"{KeyPrefix}{stamp}:{one.Id}",
            Title = NotificationText.Clip(one is null ? text.S("waitingMany") : text.S("waitingOne", NotificationText.Clip(one.Title, 120)), Notification.MaxTitleLength),
            Body = NotificationText.Clip(one is null
                ? string.Join(" · ", waiting.Select(w => w.Title))
                : one.From is { } who ? text.S("waitingFrom", who) : text.S("waitingNoFrom"), Notification.MaxBodyLength),
            Url = one is null ? "/today?attention=all&from=push" : $"/today?attention=a:{one.Id}&from=push",
            At = now,
            CreatedAt = now,
        };
        db.Notifications.Add(reminder);
        foreach (var r in rows)
        {
            r.Reminders++;
            r.LastRemindedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return reminder;
    }

    /// <summary>The task a reminder or a first push is about when it is about exactly one ("accept:{task}", "remind:{stamp}:{task}").</summary>
    public static Guid? SingleTask(Notification n)
    {
        if (n.Key.StartsWith("accept:", StringComparison.Ordinal) && Guid.TryParse(n.Key["accept:".Length..], out var task))
        {
            return task;
        }

        var parts = n.Key.Split(':');
        return parts.Length == 3 && parts[0] == "remind" && Guid.TryParse(parts[2], out var one) ? one : null;
    }

    public static bool IsReminder(Notification n) => n.Key.StartsWith(KeyPrefix, StringComparison.Ordinal);
}
