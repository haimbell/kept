using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Notifications;
using Kept.Core.Alerts;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Notifications;

/// <summary>Web Push end to end: devices and settings, the test push, and the notify job (bursts, quiet hours, cleanup).</summary>
public sealed class PushTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Malta local time in December 2026 (UTC+1). Thursday is the 3rd, Saturday the 5th, Monday the 7th.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly PushHost _host = PushHost.For(factory);

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    /// <summary>An unread Act now alert on a task the person owns.</summary>
    private Task<Guid> ActNowAsync(Guid userId, string title, DateTimeOffset at, Guid? triggerId = null) => AddAsync(userId, title, at, async (db, item) =>
    {
        var alert = new Alert { UserId = userId, Kind = AlertKind.PolicyTask, Level = AlertLevel.ActNow, WorkItemId = item.Id, TriggerEventId = triggerId, Text = title, DueAt = at.AddHours(1), CreatedAt = at };
        db.Alerts.Add(alert);
        await Task.CompletedTask;
        return alert.Id;
    });

    private async Task<Guid> AddAsync(Guid ownerId, string title, DateTimeOffset at, Func<Kept.Infrastructure.Persistence.KeptDbContext, WorkItem, Task<Guid>> then, Guid? createdBy = null)
    {
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) =>
        {
            var item = new WorkItem { Title = title, OwnerId = ownerId, CreatedById = createdBy ?? ownerId, Status = WorkStatus.Open, CreatedAt = at, UpdatedAt = at };
            db.WorkItems.Add(item);
            id = await then(db, item);
        });
        return id;
    }

    [Fact]
    public async Task A_device_subscribes_once_and_the_settings_save()
    {
        factory.Clock.Set(L(3, "10:00"));
        var (maya, _) = await _host.MemberAsync("maya.push@example.com");

        var first = await Json(await maya.GetAsync("/api/notifications", Ct));
        var key = first.GetProperty("publicKey").GetString()!;
        // The VAPID public key: an uncompressed P-256 point, base64url, the same on every call.
        var point = Convert.FromBase64String(key.Replace('-', '+').Replace('_', '/') + "=");
        Assert.Equal(65, point.Length);
        Assert.Equal(0x04, point[0]);
        Assert.True(first.GetProperty("settings").GetProperty("actNow").GetBoolean());
        Assert.Empty(first.GetProperty("devices").EnumerateArray());

        Assert.Equal(HttpStatusCode.BadRequest, (await maya.PostAsJsonAsync("/api/notifications/devices", new { endpoint = "http://push.example.com/x", p256dh = "k", auth = "a" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.PostAsJsonAsync("/api/notifications/devices", new { endpoint = "https://push.example.com/x" }, Ct)).StatusCode);
        foreach (var inside in new[] { "https://10.0.0.5/push", "https://localhost/push", "https://metadata.internal/x", "https://intranet/x" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await maya.PostAsJsonAsync("/api/notifications/devices", new { endpoint = inside, p256dh = "k", auth = "a" }, Ct)).StatusCode);
        }

        var endpoint = await PushHost.DeviceAsync(maya, "maya");
        // Subscribing the same browser again updates it.
        (await maya.PostAsJsonAsync("/api/notifications/devices", new { endpoint, p256dh = "BPk-new", auth = "auth-new", label = "Firefox on Linux" }, Ct)).EnsureSuccessStatusCode();
        var devices = (await Json(await maya.GetAsync("/api/notifications", Ct))).GetProperty("devices").EnumerateArray().ToList();
        Assert.Single(devices);
        Assert.Equal("Firefox on Linux", devices[0].GetProperty("label").GetString());
        Assert.Equal(key, (await Json(await maya.GetAsync("/api/notifications", Ct))).GetProperty("publicKey").GetString());

        var saved = await Json(await maya.PutAsJsonAsync("/api/notifications/settings", new { actNow = true, needsYou = false, morning = true }, Ct));
        Assert.False(saved.GetProperty("needsYou").GetBoolean());
        Assert.False((await Json(await maya.GetAsync("/api/notifications", Ct))).GetProperty("settings").GetProperty("needsYou").GetBoolean());

        // Someone else can't remove Maya's device; she can.
        var (omer, _) = await _host.MemberAsync("omer.push@example.com");
        var id = devices[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await omer.DeleteAsync($"/api/notifications/devices/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await maya.DeleteAsync($"/api/notifications/devices/{id}", Ct)).StatusCode);
        Assert.Empty((await Json(await maya.GetAsync("/api/notifications", Ct))).GetProperty("devices").EnumerateArray());
    }

    [Fact]
    public async Task The_test_push_reaches_every_device_and_a_gone_one_is_removed()
    {
        // Saturday: quiet hours don't hold a test.
        factory.Clock.Set(L(5, "22:00"));
        var (lea, _) = await _host.MemberAsync("lea.push@example.com");
        Assert.Equal(HttpStatusCode.Conflict, (await lea.PostAsync("/api/notifications/test", null, Ct)).StatusCode);

        var laptop = await PushHost.DeviceAsync(lea, "laptop");
        var phone = await PushHost.DeviceAsync(lea, "phone");
        _host.Push.Answers[phone] = PushResult.Gone;

        var result = await Json(await lea.PostAsync("/api/notifications/test", null, Ct));
        Assert.Equal(1, result.GetProperty("delivered").GetInt32());
        Assert.Equal(1, result.GetProperty("removed").GetInt32());
        Assert.Equal("Kept notifications are on", Assert.Single(_host.Push.To(laptop)).Title);
        var devices = (await Json(await lea.GetAsync("/api/notifications", Ct))).GetProperty("devices").EnumerateArray().ToList();
        Assert.Equal(laptop, Assert.Single(devices).GetProperty("endpoint").GetString());
    }

    [Fact]
    public async Task A_burst_of_act_now_alerts_is_one_push_sent_once()
    {
        factory.Clock.Set(L(3, "10:00"));
        var (noa, noaId) = await _host.MemberAsync("noa.push@example.com");
        var endpoint = await PushHost.DeviceAsync(noa, "noa");

        var first = await ActNowAsync(noaId, "Signup · Lumen Labs", L(3, "10:00"));
        await ActNowAsync(noaId, "Reply to Lina · Brightpath", L(3, "10:00").AddSeconds(1));
        await ActNowAsync(noaId, "Halden renewal", L(3, "10:00").AddSeconds(2));

        // Still settling: nothing yet.
        factory.Clock.Set(L(3, "10:00").AddSeconds(5));
        await _host.TickAsync();
        Assert.Empty(_host.Push.To(endpoint));

        factory.Clock.Set(L(3, "10:01"));
        await _host.TickAsync();
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Act now · Signup · Lumen Labs", push.Title);
        Assert.Equal("New for you, due 11:00 · and 2 more", push.Body);
        Assert.StartsWith("/today?task=", push.Url);
        Assert.True(_host.Push.Sent.Single(s => s.Endpoint == endpoint).Urgent);

        factory.Clock.Set(L(3, "10:05"));
        await _host.TickAsync();
        Assert.Single(_host.Push.To(endpoint));
        await _host.AsOrgAsync(async (_, db) =>
            Assert.Equal(3, await db.Notifications.CountAsync(n => n.UserId == noaId && n.Outcome == NotificationOutcome.Sent, Ct)));
        Assert.NotEqual(Guid.Empty, first);
    }

    [Fact]
    public async Task Quiet_hours_hold_a_push_until_the_working_day_unless_the_policy_interrupts()
    {
        // Friday evening, outside Mon–Fri 9–17 in Malta.
        factory.Clock.Set(L(4, "20:00"));
        var (tal, talId) = await _host.MemberAsync("tal.push@example.com");
        var endpoint = await PushHost.DeviceAsync(tal, "tal");
        await ActNowAsync(talId, "Weekly report review", L(4, "20:00"));

        Guid triggerId = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) =>
        {
            var policy = new ResponsePolicy { Name = "Key signups · interrupt", Status = PolicyStatus.On, Source = TriggerSource.Webhook, TargetMinutes = 60, DeadlineMinutes = 240, NotifyOutsideHours = true };
            db.ResponsePolicies.Add(policy);
            var trigger = new TriggerEvent { PolicyId = policy.Id, Source = TriggerSource.Webhook, ExternalId = $"t-{Guid.NewGuid():N}", OccurredAt = L(4, "20:00") };
            db.TriggerEvents.Add(trigger);
            triggerId = trigger.Id;
            await Task.CompletedTask;
        });
        await ActNowAsync(talId, "Signup · Orbit", L(4, "20:00"), triggerId);

        factory.Clock.Set(L(4, "20:01"));
        await _host.TickAsync();
        var urgent = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Act now · Signup · Orbit", urgent.Title);

        // The weekend stays quiet; Monday 09:00 brings the held one.
        factory.Clock.Set(L(5, "11:00"));
        await _host.TickAsync();
        Assert.Single(_host.Push.To(endpoint));
        factory.Clock.Set(L(7, "09:00"));
        await _host.TickAsync();
        Assert.Equal(["Act now · Signup · Orbit", "Act now · Weekly report review"], _host.Push.To(endpoint).Select(p => p.Title));
    }

    [Fact]
    public async Task A_task_to_accept_needs_you_and_is_dropped_once_handled_or_turned_off()
    {
        factory.Clock.Set(L(3, "11:00"));
        var (ori, oriId) = await _host.MemberAsync("ori.push@example.com");
        var endpoint = await PushHost.DeviceAsync(ori, "ori");
        Guid dana = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) => dana = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));

        var task = await AddAsync(oriId, "Prepare Acme renewal deck", L(3, "11:00"), (_, item) => Task.FromResult(item.Id), createdBy: dana);
        factory.Clock.Set(L(3, "11:01"));
        await _host.TickAsync();
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Needs you · Prepare Acme renewal deck", push.Title);
        Assert.Equal("From Dana Levi: accept it, pick a time, or say if you can't by then", push.Body);
        Assert.Equal($"/today?attention=a:{task}&from=push", push.Url);
        // It shares the waiting tag, so a later reminder replaces it instead of stacking.
        Assert.Equal("kept-waiting", push.Tag);

        // Accepted before the burst settled: dropped.
        await AddAsync(oriId, "Draft Globex reply", L(3, "11:01"), (_, item) => Task.FromResult(item.Id), createdBy: dana);
        await _host.TickAsync();
        await _host.AsOrgAsync(async (_, db) =>
        {
            var item = await db.WorkItems.SingleAsync(w => w.Title == "Draft Globex reply" && w.OwnerId == oriId, Ct);
            item.Status = WorkStatus.Done;
        });
        factory.Clock.Set(L(3, "11:03"));
        await _host.TickAsync();
        Assert.Single(_host.Push.To(endpoint));
        await _host.AsOrgAsync(async (_, db) =>
            Assert.Equal(NotificationOutcome.Stale, (await db.Notifications.SingleAsync(n => n.UserId == oriId && n.Title == "Draft Globex reply", Ct)).Outcome));

        // Needs you off: nothing more is queued for it.
        await ori.PutAsJsonAsync("/api/notifications/settings", new { actNow = true, needsYou = false, morning = true }, Ct);
        await AddAsync(oriId, "Review Halden contract", L(3, "11:03"), (_, item) => Task.FromResult(item.Id), createdBy: dana);
        factory.Clock.Set(L(3, "11:10"));
        await _host.TickAsync();
        Assert.Single(_host.Push.To(endpoint));
    }

    [Fact]
    public async Task Hebrew_speakers_get_hebrew_pushes()
    {
        var text = new NotificationText("he", TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem"));
        var now = new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
        Notification N(NotificationType type, string title, string body) => new() { Type = type, Key = Guid.NewGuid().ToString(), Title = title, Body = body, Url = "/today", At = now };

        var one = text.Compose([N(NotificationType.NeedsYou, "הצעת מחיר", text.S("missed", text.When(now.AddHours(-1), now)))]);
        Assert.Equal("צריך אותך · הצעת מחיר", one.Title);
        Assert.Equal("היה אמור להסתיים ב-09:00: מתי במקום?", one.Body);

        var many = text.Compose([N(NotificationType.NeedsYou, "א", "x"), N(NotificationType.NeedsYou, "ב", "y")]);
        Assert.Equal("2 דברים מחכים לך", many.Title);
        Assert.Equal("/today?attention=all", many.Url);
    }

    [Fact]
    public async Task A_priority_change_by_the_manager_who_gave_it_tells_the_person_once()
    {
        factory.Clock.Set(L(3, "11:00"));
        var (ori, oriId) = await _host.MemberAsync("ori.priority@example.com");
        var dana = await _host.LoginAsync("dana@example.com");
        var endpoint = await PushHost.DeviceAsync(ori, "ori-priority");
        var task = (await (await dana.PostAsJsonAsync("/api/tasks", new { title = "Q1 forecast", ownerId = oriId, effortSeconds = 3600 }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        string Path() => $"/api/people/{oriId}/tasks/{task}/priority";
        List<PushPayload> NeedsYou() => [.. _host.Push.To(endpoint).Where(p => p.Type == NotificationType.NeedsYou)];

        // Still waiting for Ori's reply: the push asking them to accept it is enough.
        factory.Clock.Set(L(3, "11:05"));
        (await dana.PutAsJsonAsync(Path(), new { horizon = "today", rank = 70 }, Ct)).EnsureSuccessStatusCode();
        await _host.TickAsync();
        factory.Clock.Set(L(3, "11:10"));
        await _host.TickAsync();
        Assert.StartsWith("From Dana Levi", Assert.Single(NeedsYou()).Body);

        // Accepted, then two quick changes: one push, about the latest.
        await _host.AsOrgAsync((_, db) =>
        {
            db.PlanEvents.Add(new PlanEvent { OrgId = db.CurrentOrgId!.Value, WorkItemId = task, UserId = oriId, ActorId = oriId, Kind = PlanEventKind.Claimed });
            return Task.CompletedTask;
        });
        factory.Clock.Set(L(3, "11:20"));
        (await dana.PutAsJsonAsync(Path(), new { horizon = "thisWeek", rank = 80 }, Ct)).EnsureSuccessStatusCode();
        (await dana.PutAsJsonAsync(Path(), new { horizon = "today", rank = 90 }, Ct)).EnsureSuccessStatusCode();
        await _host.TickAsync();
        factory.Clock.Set(L(3, "11:25"));
        await _host.TickAsync();
        var push = Assert.Single(NeedsYou().Skip(1));
        Assert.Equal("Needs you · Q1 forecast", push.Title);
        Assert.Equal("Dana Levi changed its priority: today. Kept replanned your week", push.Body);
        Assert.Equal($"/today?task={task}", push.Url);
    }
}
