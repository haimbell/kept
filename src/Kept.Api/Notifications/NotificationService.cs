using Kept.Api.Acceptance;
using Kept.Api.Attention;
using Kept.Api.Platform;
using Kept.Api.Routines;
using Kept.Api.Sources.Slack;
using Kept.Core.Alerts;
using Kept.Core.Calendar;
using Kept.Core.Notifications;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Notifications;

/// <summary>Whose clock a push waits for: their zone, working week and language.</summary>
public sealed record NotifyPerson(Guid Id, string Language, string ZoneId, IReadOnlyCollection<WorkingPeriod> Periods)
{
    public TimeZoneInfo Zone => TimeZoneInfo.TryFindSystemTimeZoneById(ZoneId, out var z) ? z : TimeZoneInfo.Utc;

    public bool Working(DateTimeOffset at) => WorkingClock.IsWorking(at, Periods, Zone);

    /// <summary>The person's language, zone and working week (the company's business hours until they set their own).</summary>
    public static async Task<NotifyPerson> LoadAsync(KeptDbContext db, Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Language, u.TimeZone }).SingleAsync(ct);
        var periods = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == userId).Select(h => h.Periods).SingleOrDefaultAsync(ct);
        if (periods is null)
        {
            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == db.CurrentOrgId, ct);
            periods = org.Week();
        }

        return new NotifyPerson(userId, user.Language, user.TimeZone, periods);
    }
}

/// <summary>How a person is reached now: by push (they chose it, or Slack isn't available to them) and/or by Slack DM.</summary>
public sealed record NotifyRoute(bool Push, bool Slack)
{
    public bool Any => Push || Slack;
}

public sealed record TestPushResult(int Delivered, int Failed, int Removed);

/// <summary>
/// The notify job for the current org (run by the job runner every few seconds) and the test push.
/// <list type="number">
/// <item>Finds what is new for each person who can be reached (a push device, or Slack DMs chosen and available): their unread Act now alerts (a key-client task, an
/// escalation step, a target passed or at risk, a mission nobody claimed) and what Today's "need you" strip would
/// list (a mission to claim, a task to accept, a routine someone gave them, work they gave that doesn't fit in time, a missed commitment). Each becomes a <see cref="Notification"/> once.</item>
/// <item>Sends what is pending as one push per person, once a burst has settled. Outside the person's working hours
/// (their zone and week) or on leave it waits, except an Act now whose policy may interrupt. Anything handled in the
/// meantime is dropped, and a type the person turned off is never sent.</item>
/// <item>Asks the person's check-ins (<see cref="CheckInService"/>) and sends each at once, with its answer buttons.</item>
/// <item>Reminds them, in one bundled push, of tasks still waiting for their reply (<see cref="AcceptanceReminders"/>),
/// at their reminder level's pace; that push and a lone task's first push carry Accept and Pick a time buttons, and a
/// lone routine's push Accept and Open.</item>
/// </list>
/// Each goes where the person chose: push, a Slack DM from the Kept bot, or both. Someone who chose Slack while Slack
/// isn't available to them (no bot, not connected) still gets pushes.
/// </summary>
public sealed class NotificationService(KeptDbContext db, IPushSender sender, IOptions<PushOptions> options, TimeProvider clock, SlackDm slack, CheckInService checkIns,
    AcceptanceReminders reminders, AcceptanceService acceptance, RoutineService routines, FrameMissService misses, ILogger<NotificationService> log)
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    public async Task TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var lookback = now.AddHours(-Math.Max(1, options.Value.LookbackHours));
        var people = (await db.PushDevices.GroupBy(d => d.UserId).Select(g => new { UserId = g.Key, Since = g.Min(d => d.CreatedAt) }).ToListAsync(ct))
            .ToDictionary(p => p.UserId, p => p.Since);
        if (slack.BotReady)
        {
            // Slack DMs chosen: from when they chose it (or got a device, whichever came first).
            foreach (var s in await db.NotificationSettings.AsNoTracking().Where(s => s.Channel != NotificationChannel.Push).Select(s => new { s.UserId, s.UpdatedAt }).ToListAsync(ct))
            {
                people[s.UserId] = people.TryGetValue(s.UserId, out var since) && since < s.UpdatedAt ? since : s.UpdatedAt;
            }
        }

        foreach (var (userId, since) in people)
        {
            var settings = await SettingsAsync(userId, ct);
            var route = await RouteAsync(userId, settings, ct);
            if (!route.Any)
            {
                continue;
            }

            await EnqueueAsync(userId, since > lookback ? since : lookback, now, ct);
            await db.SaveChangesAsync(ct);
            if (settings.NeedsYou)
            {
                try
                {
                    var person = await PersonAsync(userId, ct);
                    await reminders.TickAsync(person, await WorkingAsync(person, now, ct), now, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    log.LogWarning(e, "Acceptance reminders for {User} failed", userId);
                    db.ChangeTracker.Clear();
                }
            }

            try
            {
                await checkIns.TickAsync(await PersonAsync(userId, ct), settings.CheckIns, now, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One person's check-in failing must not hold up everyone's notifications.
                log.LogWarning(e, "Check-ins for {User} failed", userId);
                db.ChangeTracker.Clear();
            }
        }

        await db.SaveChangesAsync(ct);
        await DeliverAsync(now, ct);
        await db.Notifications.Where(n => n.CreatedAt < now - Keep).ExecuteDeleteAsync(ct);
        await db.CheckIns.Where(c => c.CreatedAt < now - Keep).ExecuteDeleteAsync(ct);
    }

    /// <summary>Sends the test push to every device of the person now, quiet hours or not.</summary>
    public async Task<TestPushResult> SendTestAsync(Guid userId, CancellationToken ct)
    {
        var person = await PersonAsync(userId, ct);
        var text = new NotificationText(person.Language, person.Zone);
        var devices = await db.PushDevices.Where(d => d.UserId == userId).ToListAsync(ct);
        var payload = new PushPayload(text.S("testTitle"), text.S("testBody"), "/settings/notifications", "kept-test", null);
        var before = devices.Count;
        var (delivered, failed) = await SendToAsync(devices, payload, urgent: true, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        return new TestPushResult(delivered, failed, before - devices.Count);
    }

    /// <summary>Adds what is new for the person since <paramref name="from"/>, skipping what they already got and the types they turned off.</summary>
    private async Task EnqueueAsync(Guid userId, DateTimeOffset from, DateTimeOffset now, CancellationToken ct)
    {
        var settings = await SettingsAsync(userId, ct);
        var person = await PersonAsync(userId, ct);
        var text = new NotificationText(person.Language, person.Zone);
        var found = new List<Notification>();

        if (settings.ActNow)
        {
            // An unassigned mission's own alert is the "mission to claim" below; the rest of Act now is here.
            var alerts = await db.Alerts.AsNoTracking()
                .Where(a => a.UserId == userId && a.Level == AlertLevel.ActNow && a.Kind != AlertKind.UnassignedMission && a.ReadAt == null && a.CreatedAt >= from)
                .OrderBy(a => a.CreatedAt).Take(50).ToListAsync(ct);
            var itemIds = alerts.Select(a => a.WorkItemId).OfType<Guid>().Distinct().ToList();
            var items = await db.WorkItems.AsNoTracking().Where(w => itemIds.Contains(w.Id)).Select(w => new { w.Id, w.OwnerId, w.Status }).ToDictionaryAsync(w => w.Id, ct);
            var triggerIds = alerts.Select(a => a.TriggerEventId).OfType<Guid>().Distinct().ToList();
            var interrupting = await db.TriggerEvents.AsNoTracking().Where(t => triggerIds.Contains(t.Id))
                .Join(db.ResponsePolicies, t => t.PolicyId, p => (Guid?)p.Id, (t, p) => new { t.Id, p.NotifyOutsideHours })
                .Where(x => x.NotifyOutsideHours).Select(x => x.Id).ToListAsync(ct);
            foreach (var a in alerts)
            {
                var item = a.WorkItemId is { } w ? items.GetValueOrDefault(w) : null;
                if (item is not null && item.Status != WorkStatus.Open)
                {
                    continue;
                }

                // Your own task opens on Today; an unassigned one in its claim form; a report's in their week.
                var url = item is null ? "/today"
                    : item.OwnerId == userId ? $"/today?task={item.Id}"
                    : item.OwnerId is { } owner ? $"/team/{owner}"
                    : $"/today?attention=u:{item.Id}";
                found.Add(New(userId, NotificationType.ActNow, $"alert:{a.Id}", a.Text, text.AlertLine(a.Kind, a.DueAt, now), url, a.CreatedAt,
                    a.TriggerEventId is { } t && interrupting.Contains(t)));
            }
        }

        if (settings.NeedsYou)
        {
            // The same rules as the strip on Today (AttentionItems), only what appeared since push was on.
            var me = new Actor(userId, db.CurrentOrgId!.Value, person.ZoneId, IsManager: false, IsAdmin: false);
            var missions = await AttentionItems.Unassigned(db, me).AsNoTracking()
                .Where(i => i.CreatedAt >= from && i.CreatedById != userId)
                .OrderBy(i => i.CreatedAt).Take(50).Select(i => new { i.Id, i.Title, Due = i.TargetAt ?? i.DeadlineAt, i.CreatedAt }).ToListAsync(ct);
            found.AddRange(missions.Select(m => New(userId, NotificationType.NeedsYou, $"mission:{m.Id}", m.Title,
                m.Due is { } d ? text.S("missionDue", text.When(d, now)) : text.S("mission"), $"/today?attention=u:{m.Id}", m.CreatedAt)));

            var toAccept = await AttentionItems.ToAccept(db, me).AsNoTracking()
                .Where(i => i.UpdatedAt >= from)
                .OrderBy(i => i.UpdatedAt).Take(50)
                .Select(i => new { i.Id, i.Title, i.UpdatedAt, i.AwaitsAccept, From = i.CreatedById == userId ? null : db.Users.Where(u => u.Id == i.CreatedById).Select(u => u.DisplayName).FirstOrDefault() })
                .ToListAsync(ct);
            var sources = await AttentionItems.SourcesAsync(db, toAccept.Where(a => a.AwaitsAccept).Select(a => new WorkItem { Id = a.Id, Title = a.Title, AwaitsAccept = true }), ct);
            found.AddRange(toAccept.Select(a => New(userId, NotificationType.NeedsYou, $"accept:{a.Id}", a.Title,
                a.From is { } who ? text.S("accept", who) : sources.GetValueOrDefault(a.Id) is { } source ? text.S("acceptSource", source) : text.S("acceptNoFrom"),
                $"/today?attention=a:{a.Id}&from=push", a.UpdatedAt)));

            // A routine someone else set up for them, once; their own needs no accepting.
            var routinesToAccept = await AttentionItems.RoutinesToAccept(db, me).AsNoTracking()
                .Where(r => r.UpdatedAt >= from)
                .OrderBy(r => r.UpdatedAt).Take(50)
                .Select(r => new { r.Id, r.Title, r.Cadence, r.DayOfMonth, r.Weekday, r.EffortMinutes, r.UpdatedAt,
                    From = db.Users.Where(u => u.Id == r.CreatedById).Select(u => u.DisplayName).FirstOrDefault() })
                .ToListAsync(ct);
            found.AddRange(routinesToAccept.Select(r => New(userId, NotificationType.NeedsYou, $"{RoutineService.NotificationPrefix}{r.Id}", r.Title,
                text.RoutineLine(r.From, r.Cadence, r.DayOfMonth, r.Weekday, r.EffortMinutes), RoutineService.AttentionUrl(r.Id), r.UpdatedAt)));

            // Work they gave someone that can't be done in time, once per task: they choose what happens.
            foreach (var m in (await misses.ListAsync(me, ct)).Where(m => m.At >= from))
            {
                found.Add(New(userId, NotificationType.NeedsYou, $"nofit:{m.Id}", m.Title, text.DoesntFit(m), $"/today?attention=f:{m.TaskId}", m.At));
            }

            var missed = await AttentionItems.Missed(db, me, now).AsNoTracking()
                .Where(c => c.DueAt >= from)
                .OrderBy(c => c.DueAt).Take(50)
                .Join(db.WorkItems, c => c.WorkItemId, i => i.Id, (c, i) => new { c.Id, i.Title, c.DueAt })
                .ToListAsync(ct);
            found.AddRange(missed.Select(m => New(userId, NotificationType.NeedsYou, $"missed:{m.Id}", m.Title,
                text.S("missed", text.When(m.DueAt, now)), $"/today?attention=m:{m.Id}", m.DueAt)));

            // Their work, re-prioritised by their manager: the latest change per task, while it is still open. Not
            // while it still waits for their reply: the push asking them to accept it already takes them there.
            var reprioritised = (await db.PlanEvents.AsNoTracking()
                    .Where(e => e.Kind == PlanEventKind.Reprioritised && e.UserId == userId && e.ActorId != userId && e.At >= from)
                    .Join(db.WorkItems.Where(i => i.OwnerId == userId && i.Status == WorkStatus.Open && !AttentionItems.ToAccept(db, me).Any(a => a.Id == i.Id)), e => e.WorkItemId, i => (Guid?)i.Id,
                        (e, i) => new { e.Id, e.At, TaskId = i.Id, i.Title, i.Horizon, From = db.Users.Where(u => u.Id == e.ActorId).Select(u => u.DisplayName).FirstOrDefault() })
                    .OrderByDescending(e => e.At).Take(50).ToListAsync(ct))
                .DistinctBy(e => e.TaskId);
            found.AddRange(reprioritised.Select(r => New(userId, NotificationType.NeedsYou, $"reprioritised:{r.Id}", r.Title,
                text.Reprioritised(r.From, r.Horizon), $"/today?task={r.TaskId}", r.At)));
        }

        if (found.Count == 0)
        {
            return;
        }

        var keys = found.Select(n => n.Key).ToList();
        var known = await db.Notifications.Where(n => n.UserId == userId && keys.Contains(n.Key)).Select(n => n.Key).ToListAsync(ct);
        db.Notifications.AddRange(found.Where(n => !known.Contains(n.Key)).DistinctBy(n => n.Key));
    }

    private async Task DeliverAsync(DateTimeOffset now, CancellationToken ct)
    {
        var pending = await db.Notifications.Where(n => n.Outcome == NotificationOutcome.Pending).OrderBy(n => n.At).ThenBy(n => n.Id).ToListAsync(ct);
        var debounce = TimeSpan.FromSeconds(Math.Max(0, options.Value.DebounceSeconds));
        var maxWait = TimeSpan.FromSeconds(Math.Max(0, options.Value.MaxWaitSeconds));
        foreach (var group in pending.GroupBy(n => n.UserId))
        {
            var settings = await SettingsAsync(group.Key, ct);
            var person = await PersonAsync(group.Key, ct);
            var live = new List<Notification>();
            foreach (var n in group)
            {
                if (!settings.Wants(n.Type))
                {
                    Close(n, NotificationOutcome.Off, now);
                }
                else if (!await StillNeededAsync(n, person, now, ct))
                {
                    Close(n, NotificationOutcome.Stale, now);
                }
                else
                {
                    live.Add(n);
                }
            }

            // Quiet hours: outside the person's working time, or on leave. An Act now may break the first if its policy says so.
            var away = await AwayAsync(group.Key, now, ct);
            var working = !away && person.Working(now);
            // A check-in is asked only while the person is working, and goes out at once.
            var questions = live.Where(n => n.Type == NotificationType.CheckIn).ToList();
            var due = live.Where(n => n.Type != NotificationType.CheckIn && (working || (!away && n.Type == NotificationType.ActNow && n.OutsideHours))).ToList();

            // A burst becomes one push: wait for it to settle, but not forever.
            var settling = due.Count > 0 && due.Max(n => n.At) > now - debounce && due.Min(n => n.CreatedAt) > now - maxWait;
            if (questions.Count > 0 || (due.Count > 0 && !settling))
            {
                var route = await RouteAsync(group.Key, settings, ct);
                var devices = route.Push ? await db.PushDevices.Where(d => d.UserId == group.Key).ToListAsync(ct) : [];
                var text = new NotificationText(person.Language, person.Zone);
                foreach (var n in questions)
                {
                    Close(n, await AskAsync(n, route, devices, text, now, ct) ? NotificationOutcome.Sent : NotificationOutcome.NotDelivered, now);
                }

                // The morning message and the waiting reminder are their own pushes; everything else goes out together.
                foreach (var batch in settling ? [] : due.GroupBy(n => n.Type == NotificationType.Morning ? 1 : AcceptanceReminders.IsReminder(n) ? 2 : 0))
                {
                    var items = batch.ToList();
                    var payload = batch.Key == 2 ? Reminder(items) : text.Compose(items);
                    if (items.Count == 1 && AcceptanceReminders.SingleTask(items[0]) is { } task && payload.Type == NotificationType.NeedsYou)
                    {
                        payload = await WithAcceptButtonsAsync(payload, group.Key, task, text, now, ct);
                    }
                    else if (items.Count == 1 && RoutineService.FromNotification(items[0]) is { } routine && payload.Type == NotificationType.NeedsYou)
                    {
                        payload = await WithRoutineButtonsAsync(payload, routine, text, now, ct);
                    }

                    var delivered = route.Push ? (await SendToAsync(devices, payload, items.Any(n => n.Type == NotificationType.ActNow), now, ct)).Delivered : 0;
                    // A level may send the reminder by Slack DM too, whatever channel the person chose.
                    var bySlack = route.Slack || (batch.Key == 2 && slack.BotReady && (await ReminderLevels.ForAsync(db, group.Key, ct)).BySlack
                        && await slack.SlackUserAsync(group.Key, ct) is not null);
                    if (bySlack && await slack.SendAsync(group.Key, $"{payload.Title}\n{payload.Body}", DmBlocks(payload, text), ct) is not null)
                    {
                        delivered++;
                    }

                    items.ForEach(n => Close(n, delivered > 0 ? NotificationOutcome.Sent : NotificationOutcome.NotDelivered, now));
                }
            }

            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The bundled reminder as the browser shows it: its own words, replacing the last one (and a lone task's first push).</summary>
    private static PushPayload Reminder(List<Notification> items)
    {
        var n = items.OrderByDescending(x => x.CreatedAt).First();
        return new PushPayload(n.Title, n.Body, n.Url, NotificationText.WaitingTag, NotificationType.NeedsYou);
    }

    /// <summary>A push about one waiting task: Accept (posted back with a single-use token) and Pick a time (opens Kept).</summary>
    private async Task<PushPayload> WithAcceptButtonsAsync(PushPayload payload, Guid userId, Guid task, NotificationText text, DateTimeOffset now, CancellationToken ct)
    {
        if (await acceptance.PlannedEndAsync(userId, task, now, ct) is null)
        {
            return payload; // not in the plan: nothing to accept from here, a tap opens Kept
        }

        var token = await acceptance.IssueTokenAsync(userId, task, now, ct);
        await db.SaveChangesAsync(ct);
        return payload with
        {
            Tag = NotificationText.WaitingTag,
            Token = token,
            AnswerPath = AcceptanceModule.AnswerPath,
            Actions = [new PushAction("accept", text.S("a:accept")), new PushAction("pick", text.S("a:pickTime"), $"/today?attention=a:{task}&from=push&pick=1")],
        };
    }

    /// <summary>A push about one routine waiting to be accepted: Accept (posted back with a single-use token, the manager's estimate) and Open (its form in Needs attention).</summary>
    private async Task<PushPayload> WithRoutineButtonsAsync(PushPayload payload, Guid routineId, NotificationText text, DateTimeOffset now, CancellationToken ct)
    {
        if (await routines.IssueTokenAsync(routineId, now, ct) is not { } token)
        {
            return payload; // answered meanwhile: a tap opens Kept
        }

        return payload with
        {
            Token = token,
            AnswerPath = RoutinesModule.AnswerPath,
            Actions = [new PushAction("accept", text.S("a:accept")), new PushAction("open", text.S("openKept"), RoutineService.AttentionUrl(routineId))],
        };
    }

    /// <summary>On leave now.</summary>
    private Task<bool> AwayAsync(Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.CalendarEvents.AnyAsync(e => e.UserId == userId && e.Kind == CalendarEventKind.Leave && e.Start <= now && e.End > now, ct);

    /// <summary>Inside the person's working hours and not on leave.</summary>
    private async Task<bool> WorkingAsync(NotifyPerson person, DateTimeOffset now, CancellationToken ct) => !await AwayAsync(person.Id, now, ct) && person.Working(now);

    /// <summary>A check-in: a fresh single-use token, then the push with its buttons and/or the Slack DM with its buttons.</summary>
    private async Task<bool> AskAsync(Notification n, NotifyRoute route, List<PushDevice> devices, NotificationText text, DateTimeOffset now, CancellationToken ct)
    {
        var id = Guid.Parse(n.Key["checkin:".Length..]);
        var c = await db.CheckIns.SingleOrDefaultAsync(x => x.Id == id && x.State == CheckInState.Pending, ct);
        if (c is null)
        {
            return false;
        }

        var token = CheckInService.IssueToken(c);
        await db.SaveChangesAsync(ct);
        var delivered = route.Push ? (await SendToAsync(devices, CheckInService.Push(c, n, token, text), urgent: true, now, ct)).Delivered : 0;
        if (route.Slack)
        {
            var (dmText, blocks) = checkIns.Slack(c, n, token, text);
            if (await slack.SendAsync(n.UserId, dmText, blocks, ct) is { } posted)
            {
                c.SlackChannel = posted.Channel;
                c.SlackTs = posted.Ts;
                delivered++;
            }
        }

        return delivered > 0;
    }

    /// <summary>An alert or the morning message as a Slack DM: the same words as the push, and a link into Kept.</summary>
    private System.Text.Json.Nodes.JsonArray DmBlocks(PushPayload payload, NotificationText text)
    {
        var blocks = new System.Text.Json.Nodes.JsonArray(SlackDm.Section(payload.Title), SlackDm.Context(payload.Body));
        if (slack.Link(payload.Url) is { } link)
        {
            blocks.Add(SlackDm.LinkContext(link, text.S("openKept")));
        }

        return blocks;
    }

    /// <summary>Where the person's notifications go now: Slack when they chose it and it is available to them, push when they chose it or Slack isn't.</summary>
    public async Task<NotifyRoute> RouteAsync(Guid userId, NotificationSettings settings, CancellationToken ct)
    {
        var bySlack = settings.BySlack && slack.BotReady && await slack.SlackUserAsync(userId, ct) is not null;
        var byPush = (settings.ByPush || !bySlack) && await db.PushDevices.AnyAsync(d => d.UserId == userId, ct);
        return new NotifyRoute(byPush, bySlack);
    }

    /// <summary>Sends to each device; a device the push service says is gone is deleted (and taken off the list).</summary>
    private async Task<(int Delivered, int Failed)> SendToAsync(List<PushDevice> devices, PushPayload payload, bool urgent, DateTimeOffset now, CancellationToken ct)
    {
        var (delivered, failed) = (0, 0);
        foreach (var device in devices.ToList())
        {
            switch (await sender.SendAsync(device, payload, urgent, ct))
            {
                case PushResult.Delivered:
                    device.LastSuccessAt = now;
                    device.Failures = 0;
                    delivered++;
                    break;
                case PushResult.Gone:
                    db.PushDevices.Remove(device);
                    devices.Remove(device);
                    break;
                default:
                    device.LastFailureAt = now;
                    device.Failures++;
                    failed++;
                    break;
            }
        }

        return (delivered, failed);
    }

    /// <summary>Whether it still needs the person: the alert unread and its task open, the item still on their strip.</summary>
    private async Task<bool> StillNeededAsync(Notification n, NotifyPerson person, DateTimeOffset now, CancellationToken ct)
    {
        var me = new Actor(person.Id, db.CurrentOrgId!.Value, person.ZoneId, IsManager: false, IsAdmin: false);
        if (AcceptanceReminders.IsReminder(n))
        {
            // Still something waiting (the one task, for a reminder about one).
            return AcceptanceReminders.SingleTask(n) is { } one
                ? await AttentionItems.ToAccept(db, me).AnyAsync(i => i.Id == one, ct)
                : await AttentionItems.ToAccept(db, me).AnyAsync(ct);
        }

        var colon = n.Key.IndexOf(':');
        if (colon < 0 || !Guid.TryParse(n.Key[(colon + 1)..], out var id))
        {
            return true;
        }

        return n.Key[..colon] switch
        {
            "alert" => await db.Alerts.AnyAsync(a => a.Id == id && a.ReadAt == null
                && (a.WorkItemId == null || db.WorkItems.Any(w => w.Id == a.WorkItemId && w.Status == WorkStatus.Open)), ct),
            "mission" => await AttentionItems.Unassigned(db, me).AnyAsync(i => i.Id == id, ct),
            "accept" => await AttentionItems.ToAccept(db, me).AnyAsync(i => i.Id == id, ct),
            "routine" => await AttentionItems.RoutinesToAccept(db, me).AnyAsync(r => r.Id == id, ct),
            "nofit" => await AttentionItems.DoesntFit(db, me).AnyAsync(m => m.Id == id, ct),
            "missed" => await AttentionItems.Missed(db, me, now).AnyAsync(c => c.Id == id, ct),
            // Only the latest change to a task is worth a push, and only while the task is open and already accepted.
            "reprioritised" => await db.PlanEvents.Where(e => e.Id == id).Join(db.WorkItems, e => e.WorkItemId, i => (Guid?)i.Id, (e, i) => new { e, i })
                .AnyAsync(x => x.i.Status == WorkStatus.Open && !AttentionItems.ToAccept(db, me).Any(a => a.Id == x.i.Id) && !db.PlanEvents.Any(o => o.WorkItemId == x.e.WorkItemId && o.Kind == PlanEventKind.Reprioritised && o.At > x.e.At), ct),
            "checkin" => await db.CheckIns.AnyAsync(c => c.Id == id && c.State == CheckInState.Pending, ct),
            _ => true,
        };
    }

    private static void Close(Notification n, NotificationOutcome outcome, DateTimeOffset now)
    {
        n.Outcome = outcome;
        n.SentAt = now;
    }

    private Notification New(Guid userId, NotificationType type, string key, string title, string body, string url, DateTimeOffset at, bool outsideHours = false) => new()
    {
        UserId = userId,
        Type = type,
        Key = key,
        Title = NotificationText.Clip(title, Notification.MaxTitleLength),
        Body = NotificationText.Clip(body, Notification.MaxBodyLength),
        Url = url,
        At = at,
        OutsideHours = outsideHours,
        CreatedAt = clock.GetUtcNow(),
    };

    public async Task<NotificationSettings> SettingsAsync(Guid userId, CancellationToken ct) =>
        await db.NotificationSettings.SingleOrDefaultAsync(s => s.UserId == userId, ct) ?? new NotificationSettings { UserId = userId };

    /// <summary>The person's language, zone and working week (the company's business hours until they set their own).</summary>
    public Task<NotifyPerson> PersonAsync(Guid userId, CancellationToken ct) => NotifyPerson.LoadAsync(db, userId, ct);
}
