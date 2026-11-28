using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Sources.Policies;
using Kept.Core.Alerts;
using Kept.Core.Calendar;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>Response policies end to end: the signup webhook, working-time deadlines, assignment, replanning and escalation.</summary>
public sealed class PolicyTriggerTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Malta local time in December 2026 (UTC+1). Friday is the 4th.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private static object Policy(string name, string assignment, object? namedUserId = null, object? backupUserId = null, Guid[]? eligible = null) => new
    {
        name,
        status = "on",
        source = "webhook",
        assignment,
        namedUserId,
        backupUserId,
        eligibleUserIds = eligible ?? [],
        targetMinutes = 60,
        deadlineMinutes = 24 * 60,
        clock = "ownerWorkingHours",
        taskEffortSeconds = 1800,
        taskMinBlockMinutes = 30,
        escalation = new[] { new { atPercent = 75, notify = "ownerAndManager" } },
    };

    private async Task<(string Path, string Secret)> CreateAsync(HttpClient admin, object policy)
    {
        var response = await admin.PostAsJsonAsync("/api/policies", policy, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await SourcesHost.Json(response);
        return (body.GetProperty("policy").GetProperty("webhookPath").GetString()!, body.GetProperty("webhookSecret").GetString()!);
    }

    private async Task<HttpResponseMessage> PostSignupAsync(string path, string secret, object signup, bool sign = true, string? plainSecret = null)
    {
        var body = JsonSerializer.Serialize(signup);
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (plainSecret is not null)
        {
            request.Headers.Add("X-Kept-Secret", plainSecret);
        }
        else if (sign)
        {
            request.Headers.Add("X-Kept-Signature", "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))));
        }

        return await _host.Client().SendAsync(request, Ct);
    }

    [Fact]
    public async Task The_signup_webhook_needs_the_policy_secret()
    {
        factory.Clock.Set(L(3, "10:00"));
        var admin = await _host.AdminAsync();
        var maya = await _host.MemberAsync("maya.hook@example.com");
        var (path, secret) = await CreateAsync(admin, Policy("Signups · secret", "namedPerson", maya.Id));
        Assert.Equal("/api/hooks/signup/signups-secret", path);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSignupAsync(path, secret, new { id = "s1" }, sign: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSignupAsync(path, "whsec_wrong", new { id = "s1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSignupAsync(path, secret, new { id = "s1" }, plainSecret: "whsec_wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSignupAsync("/api/hooks/signup/no-such-policy", secret, new { id = "s1" })).StatusCode);

        var signed = await PostSignupAsync(path, secret, new { id = "s1", name = "Ada Brook", company = "Lumen Labs", email = "ada@lumenlabs.example" });
        Assert.Equal(HttpStatusCode.Accepted, signed.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await PostSignupAsync(path, secret, new { id = "s2" }, plainSecret: secret)).StatusCode);

        var again = await PostSignupAsync(path, secret, new { id = "s1" });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True((await SourcesHost.Json(again)).GetProperty("duplicate").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostSignupAsync(path, secret, new { name = "no id" })).StatusCode);

        // A rotated secret replaces the old one.
        var policies = await admin.GetFromJsonAsync<JsonElement>("/api/policies", Ct);
        var policyId = policies.EnumerateArray().Single(p => p.GetProperty("webhookPath").GetString() == path).GetProperty("id").GetGuid();
        var rotated = await SourcesHost.Json(await admin.PostAsync($"/api/policies/{policyId}/webhook-secret", null, Ct));
        var fresh = rotated.GetProperty("webhookSecret").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSignupAsync(path, secret, new { id = "s3" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await PostSignupAsync(path, fresh, new { id = "s3" })).StatusCode);
    }

    [Fact]
    public async Task A_Friday_afternoon_signup_is_timed_on_working_hours_and_placed_in_the_owners_day()
    {
        factory.Clock.Set(L(4, "16:00"));
        var admin = await _host.AdminAsync();
        var maya = await _host.MemberAsync("maya.friday@example.com");
        var (path, secret) = await CreateAsync(admin, Policy("Signups · Friday", "namedPerson", maya.Id));

        var response = await PostSignupAsync(path, secret, new { id = "fri-1", name = "Ada Brook", company = "Lumen Labs", url = "https://app.example/signups/1" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await SourcesHost.Json(response);

        Assert.Equal(maya.Id, accepted.GetProperty("ownerId").GetGuid());
        // Within the hour: Friday 17:00. Within 24 working hours: Friday 1 h + Monday 8 + Tuesday 8 + Wednesday 7 = Wednesday 16:00.
        Assert.Equal(L(4, "17:00"), accepted.GetProperty("targetAt").GetDateTimeOffset());
        Assert.Equal(L(9, "16:00"), accepted.GetProperty("deadlineAt").GetDateTimeOffset());

        var taskId = accepted.GetProperty("taskId").GetGuid();
        await _host.AsOrgAsync(async (_, db) =>
        {
            var task = await db.WorkItems.SingleAsync(w => w.Id == taskId, Ct);
            Assert.Equal(("Signup · Lumen Labs", TimeClass.DeadlineBound), (task.Title, task.TimeClass));
            Assert.Equal(["signup"], task.Tags);

            // The interrupt replan put it into the rest of Maya's Friday, before its target.
            var block = await db.ScheduledBlocks.SingleAsync(b => b.WorkItemId == taskId, Ct);
            Assert.Equal(maya.Id, block.UserId);
            Assert.True(block.Start >= L(4, "16:00") && block.End <= L(4, "17:00"), $"{block.Start}–{block.End}");

            var alert = await db.Alerts.SingleAsync(a => a.WorkItemId == taskId, Ct);
            Assert.Equal((maya.Id, AlertKind.PolicyTask, AlertLevel.ActNow), (alert.UserId, alert.Kind, alert.Level));
            Assert.Equal(block.Start, alert.SlotStart);
            Assert.Equal(L(4, "17:00"), alert.DueAt);
        });

        var mine = await maya.Client.GetFromJsonAsync<JsonElement>("/api/alerts", Ct);
        Assert.Equal("policyTask", Assert.Single(mine.EnumerateArray()).GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Round_robin_rotates_and_least_loaded_picks_the_lighter_week()
    {
        factory.Clock.Set(L(3, "10:00"));
        var admin = await _host.AdminAsync();
        var a = await _host.MemberAsync("rr.a@example.com");
        var b = await _host.MemberAsync("rr.b@example.com");
        Guid[] pool = [.. new[] { a.Id, b.Id }.Order()];

        var (rr, rrSecret) = await CreateAsync(admin, Policy("Signups · round robin", "roundRobin", eligible: pool));
        var owners = new List<Guid>();
        foreach (var id in new[] { "r1", "r2", "r3" })
        {
            owners.Add((await SourcesHost.Json(await PostSignupAsync(rr, rrSecret, new { id }))).GetProperty("ownerId").GetGuid());
        }

        Assert.Equal([pool[0], pool[1], pool[0]], owners);

        // Later that day A plans four hours of research; B has only the one reply: least loaded gives it to B.
        factory.Clock.Set(L(3, "13:00"));
        (await a.Client.PostAsJsonAsync("/api/tasks", new { title = "Research", effortSeconds = 4 * 3600, splittable = true, minBlockMinutes = 60 }, Ct)).EnsureSuccessStatusCode();
        await a.Client.GetAsync("/api/day?date=2026-12-03", Ct);
        var (ll, llSecret) = await CreateAsync(admin, Policy("Signups · least loaded", "leastLoaded", eligible: [a.Id, b.Id]));
        Assert.Equal(b.Id, (await SourcesHost.Json(await PostSignupAsync(ll, llSecret, new { id = "l1" }))).GetProperty("ownerId").GetGuid());

        // An owner named by the event comes first.
        Assert.Equal(a.Id, (await SourcesHost.Json(await PostSignupAsync(ll, llSecret, new { id = "l2", ownerEmail = "RR.A@example.com" }))).GetProperty("ownerId").GetGuid());
    }

    [Fact]
    public async Task Nobody_with_room_makes_an_unassigned_mission_that_alerts_everyone_eligible_and_the_manager()
    {
        factory.Clock.Set(L(3, "10:00"));
        var admin = await _host.AdminAsync();
        var away = await _host.MemberAsync("away@example.com");
        await _host.AsOrgAsync((_, db) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { UserId = away.Id, Title = "Holiday", Start = L(1, "00:00"), End = L(12, "00:00"), Kind = CalendarEventKind.Leave });
            return Task.CompletedTask;
        });
        var (path, secret) = await CreateAsync(admin, Policy("Signups · mission", "roundRobin", eligible: [away.Id]));

        var accepted = await SourcesHost.Json(await PostSignupAsync(path, secret, new { id = "m1", company = "Lumen Labs" }));

        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("ownerId").ValueKind);
        var taskId = accepted.GetProperty("taskId").GetGuid();
        var dana = await _host.AsOrgAsync(async (_, db) => await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        await _host.AsOrgAsync(async (_, db) =>
        {
            var alerted = await db.Alerts.Where(x => x.WorkItemId == taskId && x.Kind == AlertKind.UnassignedMission).Select(x => x.UserId).ToListAsync(Ct);
            Assert.Equal(new[] { away.Id, dana }.Order(), alerted.Order());
            // Unassigned work runs on company hours: Thursday 10:00 + 1 h.
            Assert.Equal(L(3, "11:00"), (await db.WorkItems.SingleAsync(w => w.Id == taskId, Ct)).TargetAt);
        });
    }

    [Fact]
    public async Task A_target_at_risk_goes_to_the_backup_then_the_manager_hears_and_a_miss_is_recorded()
    {
        factory.Clock.Set(L(4, "16:00"));
        var admin = await _host.AdminAsync();
        var owner = await _host.MemberAsync("owner.esc@example.com");
        var backup = await _host.MemberAsync("backup.esc@example.com");
        var (path, secret) = await CreateAsync(admin, Policy("Signups · escalation", "namedPerson", owner.Id, backup.Id));
        var taskId = (await SourcesHost.Json(await PostSignupAsync(path, secret, new { id = "e1" }))).GetProperty("taskId").GetGuid();

        // The owner's slot is gone (a meeting landed): nothing planned before the target any more.
        await _host.AsOrgAsync(async (_, db) => await db.ScheduledBlocks.Where(b => b.WorkItemId == taskId).ExecuteDeleteAsync(Ct));
        factory.Clock.Set(L(4, "16:05"));
        await TickAsync();

        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.Equal(backup.Id, (await db.WorkItems.SingleAsync(w => w.Id == taskId, Ct)).OwnerId);
            Assert.True(await db.PlanEvents.AnyAsync(e => e.WorkItemId == taskId && e.Kind == PlanEventKind.Escalated, Ct));
            Assert.True(await db.Alerts.AnyAsync(a => a.WorkItemId == taskId && a.UserId == backup.Id && a.Kind == AlertKind.PolicyTask, Ct));
            Assert.True(await db.ScheduledBlocks.AnyAsync(b => b.WorkItemId == taskId && b.UserId == backup.Id, Ct));
        });

        // 75% of 24 working hours from Friday 16:00 is Wednesday 10:00.
        factory.Clock.Set(L(9, "10:30"));
        await TickAsync();
        var dana = await _host.AsOrgAsync(async (_, db) => await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        await _host.AsOrgAsync(async (_, db) =>
        {
            var escalated = await db.Alerts.Where(a => a.WorkItemId == taskId && a.Kind == AlertKind.Escalated && a.Step == "p75").Select(a => a.UserId).ToListAsync(Ct);
            Assert.Equal(new[] { backup.Id, dana }.Order(), escalated.Order());
            Assert.True(await db.Alerts.AnyAsync(a => a.WorkItemId == taskId && a.Kind == AlertKind.TargetPassed && a.UserId == backup.Id, Ct));
        });

        factory.Clock.Set(L(9, "16:01"));
        await TickAsync();
        await TickAsync();
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.Equal(1, await db.PlanEvents.CountAsync(e => e.WorkItemId == taskId && e.Kind == PlanEventKind.Missed, Ct));
            Assert.Equal(2, await db.Alerts.CountAsync(a => a.WorkItemId == taskId && a.Kind == AlertKind.Missed, Ct));
        });
    }

    [Fact]
    public async Task Only_admins_edit_policies_and_windows_must_make_sense()
    {
        var admin = await _host.AdminAsync();
        var member = await _host.MemberAsync("member.policies@example.com");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.PostAsJsonAsync("/api/policies", Policy("Nope", "roundRobin"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.GetAsync("/api/policies", Ct)).StatusCode);

        var bad = await admin.PostAsJsonAsync("/api/policies", new { name = "Bad", status = "on", source = "mailbox", assignment = "namedPerson", targetMinutes = 240, deadlineMinutes = 60 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var errors = (await SourcesHost.Json(bad)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("deadlineMinutes", out _));
        Assert.True(errors.TryGetProperty("namedUserId", out _));

        var tier = await admin.PostAsJsonAsync("/api/client-tiers", new { pattern = "not a domain", tier = "Key account" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, tier.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/client-tiers", new { pattern = "@Brightpath.example", tier = "Key account" }, Ct)).StatusCode);
        var tiers = await admin.GetFromJsonAsync<JsonElement>("/api/client-tiers", Ct);
        Assert.Contains(tiers.GetProperty("rules").EnumerateArray(), r => r.GetProperty("pattern").GetString() == "brightpath.example");
    }

    private Task TickAsync() => _host.AsOrgAsync(async (sp, _) => await sp.GetRequiredService<EscalationService>().TickAsync(Ct));
}
