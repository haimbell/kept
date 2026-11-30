using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Acceptance;
using Kept.Api.Notifications;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Notifications;

/// <summary>
/// Tasks someone gives you: the first push, the bundled reminders at the person's level (every X, at block end, in
/// working hours only), seen as a signal, any reply clearing it (Accept from the push, Can't by then with a reason),
/// reminder levels (admins edit, managers set a person's) and what the manager sees on Team.
/// </summary>
public sealed class AcceptanceTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Malta local time in December 2026 (UTC+1). Thursday is the 3rd, Friday the 4th, Monday the 7th.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly PushHost _host = PushHost.For(factory);

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private async Task<Guid> DanaAsync()
    {
        await factory.ManagerAsync();
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) => id = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        return id;
    }

    /// <summary>Dana gives the person a task, optionally with planned time for it.</summary>
    private async Task<Guid> GiveAsync(Guid to, string title, DateTimeOffset at, Guid from, DateTimeOffset? plannedStart = null, DateTimeOffset? deadline = null)
    {
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) =>
        {
            var item = new WorkItem { Title = title, OwnerId = to, CreatedById = from, Status = WorkStatus.Open, EffortSeconds = 3600, DeadlineAt = deadline, CreatedAt = at, UpdatedAt = at };
            db.WorkItems.Add(item);
            if (plannedStart is { } s)
            {
                db.ScheduledBlocks.Add(new ScheduledBlock { UserId = to, WorkItemId = item.Id, Start = s, End = s.AddHours(1), PlannedAt = at });
            }

            id = item.Id;
            await Task.CompletedTask;
        });
        return id;
    }

    private async Task<TaskAcceptance> RowAsync(Guid task, Guid user)
    {
        TaskAcceptance? row = null;
        await _host.AsOrgAsync(async (_, db) => row = await db.TaskAcceptances.AsNoTracking().SingleAsync(a => a.WorkItemId == task && a.UserId == user, Ct));
        return row!;
    }

    private async Task TickAtAsync(DateTimeOffset at)
    {
        factory.Clock.Set(at);
        await _host.TickAsync();
    }

    [Fact]
    public async Task One_bundled_reminder_repeats_every_hour_in_working_hours_until_a_reply_clears_it()
    {
        // Push is on from before the task arrives (only what appears after that is pushed).
        factory.Clock.Set(L(3, "10:00"));
        var dana = await DanaAsync();
        var (ori, oriId) = await _host.MemberAsync("ori.accept@example.com");
        var endpoint = await PushHost.DeviceAsync(ori, "ori");

        var deck = await GiveAsync(oriId, "Prepare Acme renewal deck", L(3, "10:00"), dana);
        await TickAtAsync(L(3, "10:01"));
        Assert.Equal("Needs you · Prepare Acme renewal deck", Assert.Single(_host.Push.To(endpoint)).Title);

        // Firm (the default) reminds hourly: nothing before the hour is up.
        await TickAtAsync(L(3, "10:40"));
        Assert.Single(_host.Push.To(endpoint));

        await TickAtAsync(L(3, "11:02"));
        await TickAtAsync(L(3, "11:03"));
        var reminder = _host.Push.To(endpoint)[^1];
        Assert.Equal("Still waiting for you · Prepare Acme renewal deck", reminder.Title);
        Assert.Equal("From Dana Levi, whenever you have a moment: accept, pick a time, or say if you can't by then", reminder.Body);
        Assert.Equal(NotificationText.WaitingTag, reminder.Tag);
        Assert.Equal($"/today?attention=a:{deck}&from=push", reminder.Url);
        Assert.Equal(1, (await RowAsync(deck, oriId)).Reminders);

        // A second task: its own first push, then both in one reminder an hour after the last.
        await GiveAsync(oriId, "Draft Globex reply", L(3, "11:10"), dana);
        await TickAtAsync(L(3, "11:11"));
        Assert.Equal("Needs you · Draft Globex reply", _host.Push.To(endpoint)[^1].Title);
        await TickAtAsync(L(3, "11:40"));
        Assert.Equal(3, _host.Push.To(endpoint).Count);

        await TickAtAsync(L(3, "12:04"));
        await TickAtAsync(L(3, "12:05"));
        var bundled = _host.Push.To(endpoint)[^1];
        Assert.Equal("A few things are waiting for you", bundled.Title);
        Assert.Equal("Prepare Acme renewal deck · Draft Globex reply", bundled.Body);
        Assert.Equal("/today?attention=all&from=push", bundled.Url);
        Assert.Equal(NotificationText.WaitingTag, bundled.Tag);
        Assert.Null(bundled.Actions);
        Assert.Equal(2, (await RowAsync(deck, oriId)).Reminders);

        // Outside working hours (Friday evening) and over the weekend: nothing, however long it waits.
        await TickAtAsync(L(4, "18:30"));
        await TickAtAsync(L(5, "11:00"));
        Assert.Equal(4, _host.Push.To(endpoint).Count);

        // Seen is only a signal: it doesn't stop the reminders.
        Assert.Equal(HttpStatusCode.NoContent, (await ori.PostAsJsonAsync($"/api/tasks/{deck}/seen", new { via = "push" }, Ct)).StatusCode);
        var seen = await RowAsync(deck, oriId);
        Assert.Equal("push", seen.SeenVia);
        Assert.NotNull(seen.SeenAt);

        // Any reply clears it: Can't by then (with a reason) for one, Accept for the other.
        Assert.Equal(HttpStatusCode.BadRequest, (await ori.PostAsJsonAsync($"/api/tasks/{deck}/cant-by-then", new { reason = " " }, Ct)).StatusCode);
        factory.Clock.Set(L(7, "09:05"));
        Assert.Equal(HttpStatusCode.NoContent, (await ori.PostAsJsonAsync($"/api/tasks/{deck}/cant-by-then", new { reason = "Out at the Acme offsite until Wednesday" }, Ct)).StatusCode);
        var globex = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) =>
        {
            var item = await db.WorkItems.SingleAsync(w => w.Id == deck, Ct);
            Assert.Equal(dana, item.OwnerId);
            var e = await db.PlanEvents.SingleAsync(p => p.WorkItemId == deck && p.Kind == PlanEventKind.CantByThen, Ct);
            Assert.Equal("Out at the Acme offsite until Wednesday", e.Reason);
            Assert.Equal(oriId, e.UserId);
            globex = await db.WorkItems.Where(w => w.Title == "Draft Globex reply" && w.OwnerId == oriId).Select(w => w.Id).SingleAsync(Ct);
        });
        Assert.Equal(AcceptanceReply.CantByThen, (await RowAsync(deck, oriId)).Reply);
        (await ori.PostAsJsonAsync($"/api/tasks/{globex}/commit", new { dueAt = L(8, "12:00"), picked = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(AcceptanceReply.PickedTime, (await RowAsync(globex, oriId)).Reply);

        await TickAtAsync(L(7, "11:00"));
        await TickAtAsync(L(7, "11:01"));
        Assert.Equal(4, _host.Push.To(endpoint).Count);
        Assert.Equal(0, (await Json(await ori.GetAsync("/api/attention/count", Ct))).GetProperty("toAccept").GetInt32());
    }

    [Fact]
    public async Task Accept_on_the_push_takes_the_task_at_its_planned_time_once()
    {
        // Push is on from before the task arrives (only what appears after that is pushed).
        factory.Clock.Set(L(3, "10:00"));
        var dana = await DanaAsync();
        var (lea, leaId) = await _host.MemberAsync("lea.accept@example.com");
        var endpoint = await PushHost.DeviceAsync(lea, "lea");
        var task = await GiveAsync(leaId, "Review Halden contract", L(3, "10:00"), dana, plannedStart: L(4, "10:00"));

        await TickAtAsync(L(3, "10:01"));
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal(AcceptanceModule.AnswerPath, push.AnswerPath);
        Assert.Equal(["accept", "pick"], push.Actions!.Select(a => a.Action));
        Assert.Equal($"/today?attention=a:{task}&from=push&pick=1", push.Actions![1].Open);
        Assert.NotNull(push.Token);
        Assert.Contains("\"answerPath\":\"/api/acceptance/answer\"", Kept.Api.Notifications.WebPushSender.Serialize(push));

        // Someone else signed in can't use Lea's token; the push itself (no session) can.
        var (other, _) = await _host.MemberAsync("not.lea@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync(AcceptanceModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct)).StatusCode);
        var anonymous = _host.App.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsJsonAsync(AcceptanceModule.AnswerPath, new { token = push.Token, action = "decline" }, Ct)).StatusCode);
        var answered = await anonymous.PostAsJsonAsync(AcceptanceModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal("✓ Accepted, by Fri 11:00", (await Json(answered)).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.Gone, (await anonymous.PostAsJsonAsync(AcceptanceModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsJsonAsync(AcceptanceModule.AnswerPath, new { token = new string('x', 43), action = "accept" }, Ct)).StatusCode);

        await _host.AsOrgAsync(async (_, db) =>
        {
            var c = await db.Commitments.SingleAsync(x => x.WorkItemId == task, Ct);
            Assert.Equal(L(4, "11:00"), c.DueAt);
            Assert.Equal(leaId, c.CommittedById);
        });
        Assert.Equal(AcceptanceReply.Accepted, (await RowAsync(task, leaId)).Reply);
    }

    [Fact]
    public async Task A_level_may_remind_at_the_end_of_a_block_and_leaves_urgent_work_to_act_now()
    {
        // Push is on from before the task arrives (only what appears after that is pushed).
        factory.Clock.Set(L(3, "08:55"));
        var dana = await DanaAsync();
        var admin = await factory.ManagerAsync();
        var (noa, noaId) = await _host.MemberAsync("noa.accept@example.com");
        var endpoint = await PushHost.DeviceAsync(noa, "noa");

        // Every 4 hours, and at block end.
        var level = await Json(await admin.PostAsJsonAsync("/api/reminder-levels", new { name = "Pauses too", intervalMinutes = 240, atBlockEnd = true, bySlack = false }, Ct));
        (await admin.PutAsJsonAsync($"/api/people/{noaId}/reminder-level", new { levelId = level.GetProperty("id").GetGuid() }, Ct)).EnsureSuccessStatusCode();

        await GiveAsync(noaId, "Update the Lumen onboarding doc", L(3, "09:00"), dana);
        await TickAtAsync(L(3, "09:01"));
        Assert.Single(_host.Push.To(endpoint));

        await _host.AsOrgAsync(async (_, db) =>
        {
            var own = new WorkItem { Title = "Inbox zero", OwnerId = noaId, CreatedById = noaId, Status = WorkStatus.Open, EffortSeconds = 3600 };
            db.WorkItems.Add(own);
            db.ScheduledBlocks.Add(new ScheduledBlock { UserId = noaId, WorkItemId = own.Id, Start = L(3, "09:30"), End = L(3, "10:30") });
            await Task.CompletedTask;
        });
        await TickAtAsync(L(3, "10:20"));
        Assert.Single(_host.Push.To(endpoint));
        await TickAtAsync(L(3, "10:33"));
        await TickAtAsync(L(3, "10:34"));
        Assert.Equal("Still waiting for you · Update the Lumen onboarding doc", _host.Push.To(endpoint)[^1].Title);

        // The same block end isn't reminded about twice.
        await TickAtAsync(L(3, "10:38"));
        Assert.Equal(2, _host.Push.To(endpoint).Count);

        // Urgent work given to them already interrupts as Act now: never in the gentle reminder.
        await _host.AsOrgAsync(async (_, db) =>
        {
            var task = await db.WorkItems.SingleAsync(w => w.Title == "Update the Lumen onboarding doc", Ct);
            db.Alerts.Add(new Kept.Core.Alerts.Alert { UserId = noaId, Kind = Kept.Core.Alerts.AlertKind.PolicyTask, Level = Kept.Core.Alerts.AlertLevel.ActNow, WorkItemId = task.Id, Text = task.Title, CreatedAt = L(3, "09:00"), ReadAt = L(3, "09:05") });
        });
        await TickAtAsync(L(3, "14:40"));
        await TickAtAsync(L(3, "14:41"));
        Assert.Equal(2, _host.Push.To(endpoint).Count);
    }

    [Fact]
    public void The_reminder_rule_waits_the_interval_never_nags_within_fifteen_minutes_and_takes_a_block_end()
    {
        var now = L(3, "12:00");
        var hourly = new ReminderLevel { IntervalMinutes = 60, AtBlockEnd = true };
        var noBlockEnd = new ReminderLevel { IntervalMinutes = 60, AtBlockEnd = false };
        WaitingClock W(string since, string? reminded = null) => new(Guid.NewGuid(), L(3, since), reminded is null ? null : L(3, reminded));

        Assert.Null(AcceptanceReminders.Due(hourly, [], null, null, now));
        Assert.Equal(ReminderReason.Interval, AcceptanceReminders.Due(hourly, [W("10:30")], null, null, now));
        Assert.Null(AcceptanceReminders.Due(hourly, [W("11:30")], null, null, now));
        Assert.Equal(ReminderReason.Interval, AcceptanceReminders.Due(hourly, [W("09:00", "10:59")], L(3, "10:59"), null, now));
        Assert.Null(AcceptanceReminders.Due(hourly, [W("09:00", "11:30")], L(3, "11:30"), null, now));

        // A block just ended: remind, unless something was said in the last 15 minutes or the task is brand new.
        Assert.Equal(ReminderReason.BlockEnd, AcceptanceReminders.Due(hourly, [W("09:00", "11:30")], L(3, "11:30"), L(3, "11:55"), now));
        Assert.Null(AcceptanceReminders.Due(noBlockEnd, [W("09:00", "11:30")], L(3, "11:30"), L(3, "11:55"), now));
        Assert.Null(AcceptanceReminders.Due(hourly, [W("09:00", "11:50")], L(3, "11:50"), L(3, "11:55"), now));
        Assert.Null(AcceptanceReminders.Due(hourly, [W("11:52")], null, L(3, "11:55"), now));
        Assert.Null(AcceptanceReminders.Due(hourly, [W("09:00", "11:30")], L(3, "11:30"), L(3, "11:20"), now));
        Assert.Null(AcceptanceReminders.Due(hourly, [W("09:00", "11:30")], L(3, "11:30"), L(3, "11:40"), now));

        // However a level is stored, never more often than every 15 minutes.
        var tooOften = new ReminderLevel { IntervalMinutes = 1 };
        Assert.Null(AcceptanceReminders.Due(tooOften, [W("09:00", "11:50")], L(3, "11:50"), null, now));
    }
}

/// <summary>Reminder levels and the manager's view, on a database of their own (they change the org's default).</summary>
public sealed class ReminderLevelTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly PushHost _host = PushHost.For(factory);

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private async Task<Guid> DanaAsync()
    {
        await factory.ManagerAsync();
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) => id = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        return id;
    }

    private async Task<Guid> GiveAsync(Guid to, string title, DateTimeOffset at, Guid from, DateTimeOffset? deadline = null)
    {
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) =>
        {
            var item = new WorkItem { Title = title, OwnerId = to, CreatedById = from, Status = WorkStatus.Open, EffortSeconds = 3600, DeadlineAt = deadline, CreatedAt = at, UpdatedAt = at };
            db.WorkItems.Add(item);
            id = item.Id;
            await Task.CompletedTask;
        });
        return id;
    }

    [Fact]
    public async Task People_see_their_own_level_read_only_in_their_notification_settings()
    {
        var admin = await factory.ManagerAsync();
        var (lior, liorId) = await _host.MemberAsync("lior.ownlevel@example.com");

        // No level of their own: the org's default, whatever it is now.
        var levels = (await Json(await admin.GetAsync("/api/reminder-levels", Ct))).EnumerateArray().ToList();
        var byDefault = levels.Single(l => l.GetProperty("isDefault").GetBoolean());
        var mine = (await Json(await lior.GetAsync("/api/notifications", Ct))).GetProperty("reminders");
        Assert.Equal(byDefault.GetProperty("intervalMinutes").GetInt32(), mine.GetProperty("intervalMinutes").GetInt32());
        Assert.Equal(byDefault.GetProperty("atBlockEnd").GetBoolean(), mine.GetProperty("atBlockEnd").GetBoolean());

        // Their manager sets one (shipped Relentless, left as Kept ships it): they see it, with what it does.
        var relentless = levels.Single(l => l.GetProperty("key").GetString() == "relentless").GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/people/{liorId}/reminder-level", new { levelId = relentless }, Ct)).EnsureSuccessStatusCode();
        mine = (await Json(await lior.GetAsync("/api/notifications", Ct))).GetProperty("reminders");
        Assert.Equal("relentless", mine.GetProperty("key").GetString());
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("name").ValueKind);
        Assert.Equal(30, mine.GetProperty("intervalMinutes").GetInt32());
        Assert.True(mine.GetProperty("atBlockEnd").GetBoolean());
        Assert.True(mine.GetProperty("bySlack").GetBoolean());

        // Only what the level does: no ids, default flag, head counts or who set it, and nothing the manager tracks.
        Assert.Equal(["key", "name", "intervalMinutes", "atBlockEnd", "bySlack"], mine.EnumerateObject().Select(p => p.Name));

        // Still read-only: they can't change their level or see the org's.
        Assert.Equal(HttpStatusCode.NotFound, (await lior.PutAsJsonAsync($"/api/people/{liorId}/reminder-level", new { levelId = (Guid?)null }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lior.GetAsync("/api/reminder-levels", Ct)).StatusCode);
    }

    [Fact]
    public async Task Admins_edit_the_levels_and_managers_set_a_persons_level_and_see_what_waits()
    {
        var dana = await DanaAsync();
        var admin = await factory.ManagerAsync();
        var (sam, samId) = await _host.MemberAsync("sam.accept@example.com");

        var shipped = (await Json(await admin.GetAsync("/api/reminder-levels", Ct))).EnumerateArray().ToList();
        Assert.Equal(3, shipped.Count);
        Assert.Equal(["gentle", "firm", "relentless"], shipped.Select(l => l.GetProperty("key").GetString()));
        Assert.Equal("firm", shipped.Single(l => l.GetProperty("isDefault").GetBoolean()).GetProperty("key").GetString());
        Assert.Equal(60, shipped[1].GetProperty("intervalMinutes").GetInt32());

        // Members don't manage levels, nor see anyone else's (their own shows in their notification settings).
        Assert.Equal(HttpStatusCode.Forbidden, (await sam.GetAsync("/api/reminder-levels", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await sam.GetAsync($"/api/people/{samId}/reminder-level", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/reminder-levels", new { name = "Every minute", intervalMinutes = 1, atBlockEnd = false, bySlack = false }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/reminder-levels", new { name = "", intervalMinutes = 60, atBlockEnd = false, bySlack = false }, Ct)).StatusCode);
        var floor = await Json(await admin.PostAsJsonAsync("/api/reminder-levels", new { name = "Sales floor", intervalMinutes = 45, atBlockEnd = true, bySlack = true, isDefault = true }, Ct));
        var all = (await Json(await admin.GetAsync("/api/reminder-levels", Ct))).EnumerateArray().ToList();
        Assert.Equal("Sales floor", Assert.Single(all, l => l.GetProperty("isDefault").GetBoolean()).GetProperty("name").GetString());

        // The default can't go; another can, and its people go back to the default.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/reminder-levels/{floor.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        var gentle = shipped[0].GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/people/{samId}/reminder-level", new { levelId = gentle }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(gentle, (await Json(await admin.GetAsync($"/api/people/{samId}/reminder-level", Ct))).GetProperty("effectiveLevelId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/reminder-levels/{gentle}", Ct)).StatusCode);
        var after = await Json(await admin.GetAsync($"/api/people/{samId}/reminder-level", Ct));
        Assert.Equal(JsonValueKind.Null, after.GetProperty("levelId").ValueKind);
        Assert.Equal(floor.GetProperty("id").GetGuid(), after.GetProperty("effectiveLevelId").GetGuid());

        // A shipped level may be renamed and re-timed; it keeps its key.
        var firm = shipped[1].GetProperty("id").GetGuid();
        var renamed = await Json(await admin.PutAsJsonAsync($"/api/reminder-levels/{firm}", new { name = "Steady", intervalMinutes = 90, atBlockEnd = false, bySlack = false }, Ct));
        Assert.Equal("firm", renamed.GetProperty("key").GetString());
        Assert.Equal("Steady", renamed.GetProperty("name").GetString());

        // Team: what waits for Sam, how long, reminders, seen; and "can't by then" with its reason.
        var team = (await Json(await admin.PostAsJsonAsync("/api/teams", new { name = "Accounts", managerId = dana }, Ct))).GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/teams/{team}/members", new { userIds = new[] { samId } }, Ct)).EnsureSuccessStatusCode();
        factory.Clock.Set(L(3, "10:00"));
        var waits = await GiveAsync(samId, "Renewal call notes", L(3, "09:00"), dana, deadline: L(4, "17:00"));
        var back = await GiveAsync(samId, "Globex price sheet", L(3, "09:00"), dana);
        await sam.PostAsJsonAsync($"/api/tasks/{waits}/seen", new { via = "app" }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await sam.PostAsJsonAsync($"/api/tasks/{back}/cant-by-then", new { reason = "Needs the new prices from finance first" }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await sam.GetAsync($"/api/teams/{team}/waiting", Ct)).StatusCode);
        var view = await Json(await admin.GetAsync($"/api/teams/{team}/waiting", Ct));
        var person = Assert.Single(view.GetProperty("people").EnumerateArray());
        Assert.Equal(samId, person.GetProperty("userId").GetGuid());
        Assert.True(person.GetProperty("levelIsDefault").GetBoolean());
        var item = Assert.Single(person.GetProperty("waiting").EnumerateArray());
        Assert.Equal("Renewal call notes", item.GetProperty("title").GetString());
        Assert.Equal("Dana Levi", item.GetProperty("from").GetString());
        Assert.NotEqual(JsonValueKind.Null, item.GetProperty("seenAt").ValueKind);
        Assert.Equal(L(4, "17:00"), item.GetProperty("deadlineAt").GetDateTimeOffset());
        var cant = Assert.Single(view.GetProperty("cantByThen").EnumerateArray());
        Assert.Equal("Needs the new prices from finance first", cant.GetProperty("reason").GetString());
        Assert.Equal("Globex price sheet", cant.GetProperty("title").GetString());

        // The manager also finds it in their Needs attention, until seen.
        var attention = await Json(await admin.GetAsync("/api/attention", Ct));
        Assert.Contains(attention.GetProperty("team").EnumerateArray(), e => e.GetProperty("kind").GetString() == "cantByThen" && e.GetProperty("reason").GetString() == "Needs the new prices from finance first");
    }
}
