using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Notifications;
using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>The manager screens' API: who may see what (authorisation) and what a manager never sees (privacy).</summary>
public sealed class ManagerTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026, 9:00 in Malta (UTC+1).
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm, int day = 0) =>
        new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(1)).AddDays(day).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    /// <summary>A signed-in non-admin manager.</summary>
    private async Task<(HttpClient Client, Guid Id)> ManagerOnlyAsync(string email)
    {
        await factory.ManagerAsync();
        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var org = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.FirstAsync(Ct);
            var user = new KeptUser { OrgId = org.Id, UserName = email, Email = email, DisplayName = email, Language = "en", TimeZone = "Europe/Malta" };
            Assert.True((await users.CreateAsync(user, TestPeople.Password)).Succeeded);
            await users.AddToRolesAsync(user, [Roles.Manager, Roles.Member]);
            id = user.Id;
        }

        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return (client, id);
    }

    private static async Task<Guid> CreateTeamAsync(HttpClient admin, string name, Guid? managerId, params Guid[] members)
    {
        var created = await admin.PostAsJsonAsync("/api/teams", new { name, managerId }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/teams/{id}/members", new { userIds = members }, Ct)).EnsureSuccessStatusCode();
        return id;
    }

    [Fact]
    public async Task A_member_sees_no_team_no_targets_and_nobody_else()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.auth@example.com");
        var tom = await factory.MemberAsync("tom.auth@example.com");
        var team = await CreateTeamAsync(dana, "Sales auth", null, maya.Id, tom.Id);

        foreach (var path in new[] { "/api/teams", $"/api/teams/{team}/load", $"/api/people/{tom.Id}/week", $"/api/people/{tom.Id}/history", "/api/targets", "/api/people" })
        {
            Assert.True(HttpStatusCode.Forbidden == (await maya.Client.GetAsync(path, Ct)).StatusCode, path);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PostAsJsonAsync("/api/teams", new { name = "Mine" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PutAsJsonAsync($"/api/teams/{team}/members", new { userIds = new[] { maya.Id } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PostAsJsonAsync("/api/targets", new { scope = "person", userId = maya.Id, minPercent = 0, maxPercent = 10 }, Ct)).StatusCode);
        // Their own week as their manager would see it is fine.
        Assert.Equal(HttpStatusCode.OK, (await maya.Client.GetAsync($"/api/people/{maya.Id}/week?start=2026-12-03", Ct)).StatusCode);
    }

    [Fact]
    public async Task Everyone_is_all_your_teams_at_once_and_for_an_admin_people_on_no_team_too()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var oren = await ManagerOnlyAsync("oren.everyone@example.com");
        var maya = await factory.MemberAsync("maya.everyone@example.com");
        var lea = await factory.MemberAsync("lea.everyone@example.com");
        var sam = await factory.MemberAsync("sam.noteam@example.com");
        await CreateTeamAsync(dana, "Sales everyone", null, maya.Id, lea.Id);
        await CreateTeamAsync(dana, "Partners everyone", oren.Id, lea.Id);
        var member = await factory.MemberAsync("member.everyone@example.com");

        static Dictionary<Guid, string[]> Rows(JsonElement load) => load.GetProperty("members").EnumerateArray()
            .ToDictionary(m => m.GetProperty("userId").GetGuid(), m => m.GetProperty("teams").EnumerateArray().Select(t => t.GetString()!).ToArray());

        // A manager: everyone on their teams, once, with only the teams they manage.
        var orens = await oren.Client.GetFromJsonAsync<JsonElement>("/api/teams/all/load?start=2026-12-03", Ct);
        Assert.Equal(JsonValueKind.Null, orens.GetProperty("team").ValueKind);
        var rows = Rows(orens);
        Assert.Equal([lea.Id], rows.Keys);
        Assert.Equal(["Partners everyone"], rows[lea.Id]);

        // An admin: the whole org, people on no team included, but not themselves (their plan is on Today).
        rows = Rows(await dana.GetFromJsonAsync<JsonElement>("/api/teams/all/load?start=2026-12-03", Ct));
        Assert.Equal(["Partners everyone", "Sales everyone"], rows[lea.Id]);
        Assert.Equal(["Sales everyone"], rows[maya.Id]);
        Assert.Empty(rows[sam.Id]);
        Assert.Contains(oren.Id, rows.Keys);
        var danaId = (await dana.GetFromJsonAsync<JsonElement>("/api/me", Ct)).GetProperty("id").GetGuid();
        Assert.DoesNotContain(danaId, rows.Keys);

        // A mission's suggestion and the waiting replies cover the same people.
        var mission = await (await dana.PostAsJsonAsync("/api/tasks", new { title = "Signup · Everyone Labs", unassigned = true, effortSeconds = 1800 }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var suggestion = await dana.GetFromJsonAsync<JsonElement>($"/api/teams/all/missions/{mission.GetProperty("id").GetGuid()}/suggest", Ct);
        Assert.Contains(suggestion.GetProperty("candidates").EnumerateArray(), c => c.GetProperty("userId").GetGuid() == sam.Id);
        Assert.Equal(HttpStatusCode.OK, (await oren.Client.GetAsync("/api/teams/all/waiting", Ct)).StatusCode);

        foreach (var path in new[] { "/api/teams/all/load", "/api/teams/all/waiting" })
        {
            Assert.True(HttpStatusCode.Forbidden == (await member.Client.GetAsync(path, Ct)).StatusCode, path);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await dana.GetAsync("/api/teams/nope/load", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_manager_sees_their_own_team_and_never_another()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var oren = await ManagerOnlyAsync("oren.auth@example.com");
        var maya = await factory.MemberAsync("maya.other@example.com");
        var lea = await factory.MemberAsync("lea.partners@example.com");
        var sales = await CreateTeamAsync(dana, "Sales other", null, maya.Id);
        var partners = await CreateTeamAsync(dana, "Partners", oren.Id, lea.Id);
        var mission = await (await dana.PostAsJsonAsync("/api/tasks", new { title = "Signup · Lumen Labs", unassigned = true, effortSeconds = 1800 }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);

        var teams = await oren.Client.GetFromJsonAsync<JsonElement>("/api/teams", Ct);
        Assert.Equal([partners], teams.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.OK, (await oren.Client.GetAsync($"/api/teams/{partners}/load?start=2026-12-03", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await oren.Client.GetAsync($"/api/people/{lea.Id}/week?start=2026-12-03", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.GetAsync($"/api/teams/{sales}/load", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.GetAsync($"/api/people/{maya.Id}/week", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.GetAsync($"/api/people/{maya.Id}/history", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.PostAsJsonAsync("/api/plan/fit", new { userId = maya.Id, effortSeconds = 3600 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.GetAsync($"/api/teams/{sales}/missions/{mission.GetProperty("id").GetGuid()}/suggest", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.PutAsJsonAsync($"/api/teams/{sales}/members", new { userIds = new[] { lea.Id } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.PostAsJsonAsync("/api/targets", new { scope = "person", userId = maya.Id, minPercent = 10, maxPercent = 50 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.PostAsJsonAsync("/api/targets", new { scope = "organisation", minPercent = 10, maxPercent = 50 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.PostAsJsonAsync("/api/teams", new { name = "Oren's own" }, Ct)).StatusCode);

        // Within their own team they may set a person's range.
        Assert.Equal(HttpStatusCode.Created, (await oren.Client.PostAsJsonAsync("/api/targets", new { scope = "person", userId = lea.Id, minPercent = 30, maxPercent = 70 }, Ct)).StatusCode);
        var targets = await oren.Client.GetFromJsonAsync<JsonElement>("/api/targets", Ct);
        Assert.DoesNotContain(targets.GetProperty("inheriting").EnumerateArray(), p => p.GetProperty("userId").GetGuid() == maya.Id);
    }

    [Fact]
    public async Task A_manager_sees_someone_s_tasks_by_name_but_never_a_constant_meeting_or_private_work()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.private@example.com");
        await CreateTeamAsync(dana, "Sales private", null, maya.Id);
        Guid therapyId = Guid.Empty, gymId = Guid.Empty;
        await factory.AsOrgAsync((db, org) =>
        {
            var therapy = new Constant { OrgId = org, OwnerId = maya.Id, Name = "Therapy session", Days = [DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(15, 30), WindowEnd = new(16, 15), ManagerSees = ConstantVisibility.Unnamed };
            var gym = new Constant { OrgId = org, OwnerId = maya.Id, Name = "Gym class", Days = [DayOfWeek.Thursday], DurationMinutes = 60, WindowStart = new(12, 0), WindowEnd = new(13, 0), ManagerSees = ConstantVisibility.Busy };
            db.Constants.AddRange(therapy, gym);
            (therapyId, gymId) = (therapy.Id, gym.Id);
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Doctor appointment", Start = Local("10:00"), End = Local("11:00") });
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Fertility clinic", Start = Local("00:00", 1), End = Local("00:00", 2), AllDay = true, Kind = CalendarEventKind.Leave });
            // From her personal account: hers alone.
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Secret side project", EffortSeconds = 3600, Private = true });
            return Task.CompletedTask;
        });
        (await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Call Lumen to set a meeting", effortSeconds = 1800 }, Ct)).EnsureSuccessStatusCode();
        (await dana.PostAsJsonAsync("/api/tasks", new { title = "Renewal plan · Ostra", ownerId = maya.Id, effortSeconds = 3600 }, Ct)).EnsureSuccessStatusCode();
        var team = (await dana.GetFromJsonAsync<JsonElement>("/api/teams", Ct)).EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Sales private").GetProperty("id").GetGuid();

        var week = await dana.GetStringAsync($"/api/people/{maya.Id}/week?start=2026-12-03", Ct);
        var history = await dana.GetStringAsync($"/api/people/{maya.Id}/history", Ct);
        var load = await dana.GetStringAsync($"/api/teams/{team}/load?start=2026-12-03", Ct);
        var fit = await (await dana.PostAsJsonAsync("/api/plan/fit", new { userId = maya.Id, effortSeconds = 7 * 3600, date = "2026-12-03", horizon = "today", rank = 100 }, Ct)).Content.ReadAsStringAsync(Ct);

        foreach (var (name, body) in new[] { ("week", week), ("history", history), ("load", load), ("fit", fit) })
        {
            foreach (var secret in new[] { "Therapy", "Gym", "Doctor", "Fertility", "Secret side project", therapyId.ToString(), gymId.ToString() })
            {
                Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{name} leaked {secret}");
            }
        }

        var thursday = JsonDocument.Parse(week).RootElement.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == "2026-12-03");
        // The unnamed constant is known room only: no name, no id, no time.
        var room = Assert.Single(thursday.GetProperty("constants").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, room.GetProperty("name").ValueKind);
        Assert.Equal(45, room.GetProperty("minutes").GetInt32());
        Assert.Equal(["name", "minutes", "setByManager"], room.EnumerateObject().Select(p => p.Name));
        // Nothing busy marks where it is: its slot reads as free time.
        var items = thursday.GetProperty("items").EnumerateArray().ToList();
        var therapy = (Start: Local("15:30"), End: Local("16:15"));
        Assert.DoesNotContain(items, i => i.GetProperty("kind").GetString() != "free"
            && i.GetProperty("start").GetDateTimeOffset() < therapy.End && i.GetProperty("end").GetDateTimeOffset() > therapy.Start);
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "free"
            && i.GetProperty("start").GetDateTimeOffset() <= therapy.Start && i.GetProperty("end").GetDateTimeOffset() >= therapy.End);
        // Her tasks are by name, marked when the manager gave them; meetings, private work and the rest are plain busy.
        var tasks = JsonDocument.Parse(week).RootElement.GetProperty("days").EnumerateArray().SelectMany(d => d.GetProperty("items").EnumerateArray())
            .Where(i => i.GetProperty("kind").GetString() == "task").ToList();
        Assert.Contains(tasks, i => i.GetProperty("title").GetString() == "Renewal plan · Ostra" && i.GetProperty("fromYou").GetBoolean());
        Assert.Contains(tasks, i => i.GetProperty("title").GetString() == "Call Lumen to set a meeting" && !i.GetProperty("fromYou").GetBoolean());
        Assert.All(items.Where(i => i.GetProperty("kind").GetString() != "task"), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("title").ValueKind));
        // Leave shows as off, without its reason.
        var friday = JsonDocument.Parse(week).RootElement.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == "2026-12-04");
        Assert.Contains(friday.GetProperty("items").EnumerateArray(), i => i.GetProperty("kind").GetString() == "off");
    }

    [Fact]
    public async Task Team_load_counts_work_over_available_time_against_the_most_specific_range()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.load@example.com");
        var team = await CreateTeamAsync(dana, "Sales load", null, maya.Id);
        await factory.AsOrgAsync((db, org) =>
        {
            // A 1-hour meeting each weekday and a 45-minute constant on Thursday: 5 h of 40 h less 45 min.
            for (var d = -3; d <= 1; d++)
            {
                db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Standup", Start = Local("09:00", d), End = Local("10:00", d) });
            }

            db.Constants.Add(new Constant { OrgId = org, OwnerId = maya.Id, Name = "Lunch", Days = [DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(12, 0), WindowEnd = new(14, 0) });
            db.LoadTargets.Add(new LoadTarget { OrgId = org, Scope = LoadTargetScope.Team, TeamId = team, MinPercent = 55, MaxPercent = 80 });
            return Task.CompletedTask;
        });

        var load = await dana.GetFromJsonAsync<JsonElement>($"/api/teams/{team}/load?start=2026-12-03", Ct);

        Assert.Equal("2026-11-30", load.GetProperty("weekStart").GetString());
        Assert.Equal(5, load.GetProperty("days").GetArrayLength());
        var row = Assert.Single(load.GetProperty("members").EnumerateArray());
        var summary = row.GetProperty("load");
        Assert.Equal(300, summary.GetProperty("workMinutes").GetInt32());
        Assert.Equal(5 * 480 - 45, summary.GetProperty("availableMinutes").GetInt32());
        Assert.Equal(13, summary.GetProperty("percent").GetInt32());
        Assert.Equal("under", summary.GetProperty("status").GetString());
        Assert.False(summary.GetProperty("flagged").GetBoolean());
        Assert.Equal(("team", "Sales load", 55), (summary.GetProperty("range").GetProperty("from").GetString(), summary.GetProperty("range").GetProperty("fromLabel").GetString(), summary.GetProperty("range").GetProperty("minPercent").GetInt32()));
        Assert.Equal((false, false), (row.GetProperty("connected").GetProperty("mailbox").GetBoolean(), row.GetProperty("connected").GetProperty("calendar").GetBoolean()));
    }

    [Fact]
    public async Task Team_shows_who_Kept_cannot_reach_by_push_no_device_or_recent_pushes_failing()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var ok = await factory.MemberAsync("reach.ok@example.com");
        var none = await factory.MemberAsync("reach.none@example.com");
        var failing = await factory.MemberAsync("reach.failing@example.com");
        var team = await CreateTeamAsync(dana, "Reach", null, ok.Id, none.Id, failing.Id);
        await factory.AsOrgAsync((db, org) =>
        {
            PushDevice Device(Guid user, string id, int failures) => new()
            {
                OrgId = org, UserId = user, Endpoint = $"https://fcm.googleapis.com/fcm/send/{id}", P256dh = "p", Auth = "a", Label = "Chrome on macOS", Failures = failures,
            };

            // One device failing is fine while another still delivers; every device failing three times in a row is not.
            db.PushDevices.AddRange(Device(ok.Id, "ok-1", 0), Device(ok.Id, "ok-2", 5), Device(failing.Id, "failing-1", 3), Device(failing.Id, "failing-2", 4));
            return Task.CompletedTask;
        });

        var load = await dana.GetFromJsonAsync<JsonElement>($"/api/teams/{team}/load?start=2026-12-03", Ct);

        var push = load.GetProperty("members").EnumerateArray().ToDictionary(m => m.GetProperty("userId").GetGuid(), m => m.GetProperty("push").GetString());
        Assert.Equal("reachable", push[ok.Id]);
        Assert.Equal("noDevice", push[none.Id]);
        Assert.Equal("failing", push[failing.Id]);
        // Only the fact: no endpoint (a push address anyone could post to) ever reaches the manager.
        Assert.DoesNotContain("fcm.googleapis.com", load.GetRawText());
    }

    [Fact]
    public async Task Kept_suggests_the_least_loaded_who_can_fit_a_mission_and_the_manager_confirms()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var busy = await factory.MemberAsync("busy.mission@example.com");
        var light = await factory.MemberAsync("light.mission@example.com");
        var team = await CreateTeamAsync(dana, "Sales missions", null, busy.Id, light.Id);
        await factory.AsOrgAsync((db, org) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = busy.Id, Title = "Workshop", Start = Local("09:00"), End = Local("17:00") });
            return Task.CompletedTask;
        });
        var mission = (await (await dana.PostAsJsonAsync("/api/tasks", new { title = "Signup · Lumen Labs", unassigned = true, effortSeconds = 1800, targetAt = Local("16:00") }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var suggestion = await dana.GetFromJsonAsync<JsonElement>($"/api/teams/{team}/missions/{mission}/suggest", Ct);
        Assert.Equal(light.Id, suggestion.GetProperty("suggested").GetGuid());
        Assert.False(suggestion.GetProperty("candidates").EnumerateArray().Single(c => c.GetProperty("userId").GetGuid() == busy.Id).GetProperty("fits").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await dana.PostAsJsonAsync($"/api/teams/{team}/missions/{mission}/assign", new { userId = light.Id }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await dana.PostAsJsonAsync($"/api/teams/{team}/missions/{mission}/assign", new { userId = busy.Id }, Ct)).StatusCode);
        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal(light.Id, (await db.WorkItems.SingleAsync(i => i.Id == mission, Ct)).OwnerId);
            Assert.True(await db.PlanEvents.AnyAsync(e => e.WorkItemId == mission && e.Kind == PlanEventKind.Claimed, Ct));
        });
    }

    [Fact]
    public async Task Admins_manage_teams_people_and_targets()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();

        var created = await dana.PostAsJsonAsync("/api/people", new { displayName = "Sam Ortiz", email = "sam.admin@example.com", jobRole = "Sales rep", access = "member" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var sam = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var samId = sam.GetProperty("person").GetProperty("id").GetGuid();
        Assert.True(sam.GetProperty("invite").GetProperty("emailed").GetBoolean());

        var team = await CreateTeamAsync(dana, "Sales admin", samId, samId);
        var people = await dana.GetFromJsonAsync<JsonElement>("/api/people", Ct);
        Assert.Equal("manager", people.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == samId).GetProperty("access").GetString());
        Assert.Equal(HttpStatusCode.OK, (await dana.PutAsJsonAsync($"/api/people/{samId}", new { jobRole = "Account owner" }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await dana.PostAsJsonAsync("/api/targets", new { scope = "role", role = "Account owner", minPercent = 60, maxPercent = 85 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await dana.PostAsJsonAsync("/api/targets", new { scope = "role", role = "account owner", minPercent = 10, maxPercent = 20 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await dana.PostAsJsonAsync("/api/targets", new { scope = "team", teamId = team, minPercent = 90, maxPercent = 20 }, Ct)).StatusCode);
        var targets = await dana.GetFromJsonAsync<JsonElement>("/api/targets", Ct);
        var inherited = targets.GetProperty("inheriting").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == samId).GetProperty("range");
        Assert.Equal(("role", 60), (inherited.GetProperty("from").GetString(), inherited.GetProperty("minPercent").GetInt32()));

        Assert.Equal(HttpStatusCode.NoContent, (await dana.DeleteAsync($"/api/teams/{team}", Ct)).StatusCode);
        await factory.AsOrgAsync(async (db, _) => Assert.False(await db.Set<Team>().AnyAsync(t => t.Id == team, Ct)));
    }

    [Fact]
    public async Task A_manager_changes_the_priority_of_someone_s_work_but_never_their_private_work()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var oren = await ManagerOnlyAsync("oren.priority@example.com");
        var maya = await factory.MemberAsync("maya.priority@example.com");
        await CreateTeamAsync(dana, "Sales priority", oren.Id, maya.Id);
        async Task<Guid> Created(HttpResponseMessage r) => (await r.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var given = await Created(await oren.Client.PostAsJsonAsync("/api/tasks", new { title = "Q1 forecast", ownerId = maya.Id, effortSeconds = 3600 }, Ct));
        var fromDana = await Created(await dana.PostAsJsonAsync("/api/tasks", new { title = "Renewal plan · Ostra", ownerId = maya.Id, effortSeconds = 3600 }, Ct));
        var own = await Created(await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Own side work", effortSeconds = 3600 }, Ct));
        string Path(Guid task) => $"/api/people/{maya.Id}/tasks/{task}/priority";

        var current = await oren.Client.GetFromJsonAsync<JsonElement>(Path(given), Ct);
        Assert.Equal("thisWeek", current.GetProperty("horizon").GetString());
        var saved = await oren.Client.PutAsJsonAsync(Path(given), new { horizon = "today", rank = 90 }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await factory.AsOrgAsync(async (db, _) =>
        {
            var item = await db.WorkItems.SingleAsync(i => i.Id == given, Ct);
            Assert.Equal((Horizon.Today, 90, true), (item.Horizon, item.Rank, item.RankPinned));
            var e = await db.PlanEvents.SingleAsync(e => e.WorkItemId == given && e.Kind == PlanEventKind.Reprioritised, Ct);
            Assert.Equal((maya.Id, oren.Id), (e.UserId, e.ActorId));
            Assert.Equal(["horizon", "rank"], e.Changed);
        });

        // Her own work and work someone else gave her too: Kept is where her work is prioritised.
        Assert.Equal(HttpStatusCode.OK, (await oren.Client.PutAsJsonAsync(Path(own), new { horizon = "whenThereIsRoom", rank = 10 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await oren.Client.PutAsJsonAsync(Path(fromDana), new { horizon = "today", rank = 90 }, Ct)).StatusCode);

        // Private work, and anything for a person you don't manage, is "not found"; a member can't at all.
        Guid secret = Guid.Empty;
        await factory.AsOrgAsync((db, org) =>
        {
            var item = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Personal errand", EffortSeconds = 600, Private = true };
            db.WorkItems.Add(item);
            secret = item.Id;
            return Task.CompletedTask;
        });
        Assert.Equal(HttpStatusCode.NotFound, (await oren.Client.GetAsync(Path(secret), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await oren.Client.PutAsJsonAsync(Path(secret), new { horizon = "today", rank = 90 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Client.PutAsJsonAsync($"/api/people/{oren.Id}/tasks/{given}/priority", new { horizon = "today", rank = 1 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Client.PutAsJsonAsync(Path(given), new { horizon = "today", rank = 1 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await oren.Client.PutAsJsonAsync(Path(given), new { horizon = "today", rank = 101 }, Ct)).StatusCode);
        await factory.AsOrgAsync(async (db, _) => Assert.Equal(WorkItem.DefaultRank, (await db.WorkItems.SingleAsync(i => i.Id == secret, Ct)).Rank));
    }

    [Fact]
    public async Task A_manager_sees_someone_s_time_off_as_dates_only_and_only_for_their_own_people()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var oren = await ManagerOnlyAsync("oren.timeoff@example.com");
        var maya = await factory.MemberAsync("maya.timeoff@example.com");
        var lea = await factory.MemberAsync("lea.timeoff@example.com");
        await CreateTeamAsync(dana, "Sales time off", null, maya.Id);
        await CreateTeamAsync(dana, "Partners time off", oren.Id, lea.Id);
        await factory.AsOrgAsync((db, org) =>
        {
            CalendarEvent Off(string title, DateTimeOffset start, DateTimeOffset end, CalendarEventKind kind = CalendarEventKind.Leave, bool allDay = true) =>
                new() { OrgId = org, UserId = maya.Id, Title = title, Start = start, End = end, AllDay = allDay, Kind = kind };
            db.CalendarEvents.AddRange(
                Off("Fertility clinic", Local("00:00", 1), Local("00:00", 2)),
                Off("Christmas", Local("00:00", 22), Local("00:00", 23), CalendarEventKind.Holiday),
                // Two entries back to back read as one stretch: how many there were doesn't show either.
                Off("Family trip", Local("00:00", 25), Local("00:00", 26)),
                Off("Family trip, day 2", Local("00:00", 26), Local("00:00", 27)),
                Off("Dentist", Local("10:00", 34), Local("12:00", 34), allDay: false),
                Off("Board meeting", Local("14:00", 1), Local("15:00", 1), CalendarEventKind.Meeting, allDay: false),
                Off("Birthday", Local("00:00", 5), Local("00:00", 6), CalendarEventKind.Note),
                // Outside the window: more than 3 months back.
                Off("Old leave", Local("00:00", -120), Local("00:00", -119)));
            return Task.CompletedTask;
        });

        var path = $"/api/people/{maya.Id}/time-off";
        var body = await dana.GetStringAsync(path, Ct);
        foreach (var secret in new[] { "Fertility", "Christmas", "Family", "Dentist", "Board", "Birthday", "Old leave", "title" })
        {
            Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"time off leaked {secret}");
        }

        var result = JsonDocument.Parse(body).RootElement;
        Assert.Equal(("2026-09-03", "2027-06-03"), (result.GetProperty("from").GetString(), result.GetProperty("to").GetString()));
        var periods = result.GetProperty("periods").EnumerateArray()
            .Select(p => (p.GetProperty("from").GetString(), p.GetProperty("to").GetString(), p.GetProperty("wholeDays").GetBoolean())).ToList();
        Assert.Equal([("2026-12-04", "2026-12-04", true), ("2026-12-25", "2026-12-25", true), ("2026-12-28", "2026-12-29", true), ("2027-01-06", "2027-01-06", false)], periods);
        // From their calendar: dates and where it came from, never a name (only Kept's public holidays are named).
        Assert.Equal(["from", "to", "start", "end", "wholeDays", "source", "name", "country"], result.GetProperty("periods")[0].EnumerateObject().Select(p => p.Name));
        Assert.All(result.GetProperty("periods").EnumerateArray(), p =>
            Assert.Equal(("calendar", JsonValueKind.Null), (p.GetProperty("source").GetString(), p.GetProperty("name").ValueKind)));

        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lea.Client.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await oren.Client.GetAsync($"/api/people/{lea.Id}/time-off", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await maya.Client.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_manager_finds_any_of_someone_s_tasks_by_title_but_never_their_private_work()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var oren = await ManagerOnlyAsync("oren.find@example.com");
        var maya = await factory.MemberAsync("maya.find@example.com");
        var lea = await factory.MemberAsync("lea.find@example.com");
        await CreateTeamAsync(dana, "Sales find", oren.Id, maya.Id);
        await CreateTeamAsync(dana, "Partners find", null, lea.Id);
        async Task<Guid> Created(HttpResponseMessage r) => (await r.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var given = await Created(await oren.Client.PostAsJsonAsync("/api/tasks", new { title = "Quokka forecast for Q1", ownerId = maya.Id, effortSeconds = 3600 }, Ct));
        await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Quokka demo prep", effortSeconds = 1800 }, Ct);
        await lea.Client.PostAsJsonAsync("/api/tasks", new { title = "Quokka partner deck", effortSeconds = 1800 }, Ct);
        await factory.AsOrgAsync((db, org) =>
        {
            // From the CRM, finished weeks ago, and private work from her personal account.
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Quokka renewal call", EffortSeconds = 1800, SourceUrl = "https://app.twenty.com/object/company/co-quokka" });
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Quokka onboarding notes", EffortSeconds = 1800, Status = WorkStatus.Done, CompletedAt = NineLocal.AddDays(-30) });
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Quokka private appointment", EffortSeconds = 1800, Private = true });
            return Task.CompletedTask;
        });
        (await oren.Client.GetAsync($"/api/people/{maya.Id}/week?start=2026-12-03", Ct)).EnsureSuccessStatusCode();

        var path = $"/api/people/{maya.Id}/tasks?q=quokka";
        var body = await oren.Client.GetStringAsync(path, Ct);
        Assert.DoesNotContain("private appointment", body, StringComparison.OrdinalIgnoreCase);
        var hits = JsonDocument.Parse(body).RootElement.EnumerateArray().ToDictionary(h => h.GetProperty("title").GetString()!);
        Assert.Equal(["Quokka demo prep", "Quokka forecast for Q1", "Quokka onboarding notes", "Quokka renewal call"], hits.Keys.Order());
        Assert.Equal("done", hits["Quokka onboarding notes"].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, hits["Quokka onboarding notes"].GetProperty("nextStart").ValueKind);
        var forecast = hits["Quokka forecast for Q1"];
        Assert.Equal((given, "open", true), (forecast.GetProperty("taskId").GetGuid(), forecast.GetProperty("status").GetString(), forecast.GetProperty("fromYou").GetBoolean()));
        Assert.True(forecast.GetProperty("nextStart").GetDateTimeOffset() >= NineLocal);
        Assert.False(hits["Quokka demo prep"].GetProperty("fromYou").GetBoolean());

        // Her own private work doesn't match even for her; someone else's people are not yours to search.
        Assert.DoesNotContain("private appointment", await maya.Client.GetStringAsync(path, Ct), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.Client.GetAsync($"/api/people/{lea.Id}/tasks?q=quokka", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lea.Client.GetAsync(path, Ct)).StatusCode);
        Assert.Equal("[]", await oren.Client.GetStringAsync($"/api/people/{maya.Id}/tasks?q=", Ct));
    }

    [Fact]
    public async Task The_person_plan_looks_like_their_own_week_but_never_shows_private_meetings_constants_leave_or_private_work()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.plan@example.com");
        var other = await factory.MemberAsync("noa.plan@example.com");
        await CreateTeamAsync(dana, "Sales plan", null, maya.Id);
        Guid therapyId = Guid.Empty;
        await factory.AsOrgAsync((db, org) =>
        {
            var therapy = new Constant { OrgId = org, OwnerId = maya.Id, Name = "Therapy session", Days = [DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(15, 30), WindowEnd = new(16, 15), ManagerSees = ConstantVisibility.Unnamed };
            db.Constants.Add(therapy);
            therapyId = therapy.Id;
            db.Constants.Add(new Constant { OrgId = org, OwnerId = maya.Id, Name = "Gym class", Days = [DayOfWeek.Thursday], DurationMinutes = 60, WindowStart = new(12, 0), WindowEnd = new(13, 0), ManagerSees = ConstantVisibility.Busy });
            // From her personal calendar, marked Private: hers alone.
            var personal = db.Connections.Add(new Connection { OrgId = org, Provider = "google-calendar", Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "maya@gmail.example", Private = true }).Entity;
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, ConnectionId = personal.Id, Title = "Doctor appointment", Start = Local("10:00"), End = Local("11:00") });
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Fertility clinic", Start = Local("00:00", 1), End = Local("00:00", 2), AllDay = true, Kind = CalendarEventKind.Leave });
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Secret side project", EffortSeconds = 3600, Private = true, Horizon = Horizon.Today });
            return Task.CompletedTask;
        });
        (await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Call Lumen to set a meeting", effortSeconds = 1800, horizon = "today" }, Ct)).EnsureSuccessStatusCode();
        var given = (await (await dana.PostAsJsonAsync("/api/tasks", new { title = "Renewal plan · Ostra", ownerId = maya.Id, effortSeconds = 3600, horizon = "today" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var body = await dana.GetStringAsync($"/api/people/{maya.Id}/plan?start=2026-12-03", Ct);
        foreach (var secret in new[] { "Therapy", "Gym", "Doctor", "Fertility", "Secret side project", therapyId.ToString() })
        {
            Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"plan leaked {secret}");
        }

        var plan = JsonDocument.Parse(body).RootElement;
        var days = plan.GetProperty("week").GetProperty("days").EnumerateArray().ToList();
        var titles = days.SelectMany(d => d.GetProperty("blocks").EnumerateArray()).Select(b => b.GetProperty("task").GetProperty("title").GetString()).ToList();
        Assert.Contains("Renewal plan · Ostra", titles);
        Assert.Contains("Call Lumen to set a meeting", titles);
        Assert.Equal([given], plan.GetProperty("fromYou").EnumerateArray().Select(x => x.GetGuid()));
        // The private meeting and private work are "Personal · busy", busy and leave carry no title; constants are never
        // placed in time, only known room.
        Assert.All(days.SelectMany(d => d.GetProperty("events").EnumerateArray()), e => Assert.Contains(e.GetProperty("title").GetString(), new[] { "", WorkItem.PrivateTitle }));
        Assert.All(days, d => Assert.Empty(d.GetProperty("constants").EnumerateArray()));
        var thursday = days.Single(d => d.GetProperty("date").GetString() == "2026-12-03");
        Assert.Contains(thursday.GetProperty("events").EnumerateArray(), e => e.GetProperty("kind").GetString() == "meeting" && e.GetProperty("start").GetDateTimeOffset() <= Local("10:00")
            && e.GetProperty("title").GetString() == WorkItem.PrivateTitle);
        Assert.Equal(45, Assert.Single(plan.GetProperty("rooms").GetProperty("2026-12-03").EnumerateArray()).GetProperty("minutes").GetInt32());

        Assert.Equal(HttpStatusCode.Forbidden, (await other.Client.GetAsync($"/api/people/{maya.Id}/plan", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_person_plan_shows_past_work_by_title_and_state_meetings_by_title_and_gone_work_as_busy()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.past@example.com");
        await CreateTeamAsync(dana, "Sales past", null, maya.Id);
        var managerId = (await dana.GetFromJsonAsync<JsonElement>("/api/me", Ct)).GetProperty("id").GetGuid();
        Guid doneId = Guid.Empty, startedId = Guid.Empty, trackedId = Guid.Empty, freshId = Guid.Empty;
        await factory.AsOrgAsync((db, org) =>
        {
            var personal = db.Connections.Add(new Connection { OrgId = org, Provider = "google-calendar", Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "maya@gmail.example", Private = true }).Entity;
            var work = db.Connections.Add(new Connection { OrgId = org, Provider = "google-calendar", Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "maya@halden.example" }).Entity;
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, ConnectionId = work.Id, Title = "Pipeline review", Start = Local("13:00"), End = Local("14:00"), Url = "https://meet.example/abc" });
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, ConnectionId = personal.Id, Title = "Dentist", Start = Local("15:00"), End = Local("16:00") });

            // Yesterday: deadline work done (Dana gave it), an hour on work still open, work since dropped, a private errand done.
            var done = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = managerId, Title = "Ship the Ostra contract", EffortSeconds = 3600, TimeClass = TimeClass.DeadlineBound, DeadlineAt = Local("17:00", -1), Status = WorkStatus.Done, CompletedAt = Local("11:00", -1) };
            var started = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Renewal deck", EffortSeconds = 3 * 3600, Horizon = Horizon.ThisWeek };
            var tracked = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Call Lumen back", EffortSeconds = 1800, Horizon = Horizon.ThisWeek };
            var fresh = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Quarterly numbers", EffortSeconds = 3600, Horizon = Horizon.ThisWeek };
            var dropped = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Old lead clean-up", EffortSeconds = 3600, Status = WorkStatus.Dropped };
            var errand = new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Private errand", EffortSeconds = 3600, Private = true, Status = WorkStatus.Done, CompletedAt = Local("16:00", -1) };
            db.WorkItems.AddRange(done, started, tracked, fresh, dropped, errand);
            (doneId, startedId, trackedId, freshId) = (done.Id, started.Id, tracked.Id, fresh.Id);
            foreach (var (item, from) in new[] { (done, "10:00"), (started, "11:00"), (dropped, "14:00"), (errand, "15:00") })
            {
                db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = org, UserId = maya.Id, WorkItemId = item.Id, Start = Local(from, -1), End = Local(from, -1).AddHours(1), PlannedAt = Local("08:00", -1) });
            }

            db.TimeEntries.Add(new TimeEntry { OrgId = org, UserId = maya.Id, WorkItemId = tracked.Id, Start = Local("12:00", -1), End = Local("12:10", -1), Source = TimeEntrySource.Prompt });
            return Task.CompletedTask;
        });

        var body = await dana.GetStringAsync($"/api/people/{maya.Id}/plan?start=2026-12-03", Ct);
        foreach (var secret in new[] { "Dentist", "Private errand", "Old lead", "meet.example" })
        {
            Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"plan leaked {secret}");
        }

        var plan = JsonDocument.Parse(body).RootElement;
        var days = plan.GetProperty("week").GetProperty("days").EnumerateArray().ToList();
        var blocks = days.SelectMany(d => d.GetProperty("blocks").EnumerateArray()).Where(b => b.GetProperty("task").ValueKind == JsonValueKind.Object).ToList();
        string StateOf(Guid id) => blocks.First(b => b.GetProperty("task").GetProperty("id").GetGuid() == id).GetProperty("state").GetString()!;
        // Done work keeps its title, its type (deadline) and the done mark; open work is started only once Start recorded time, not because its block passed.
        var doneBlock = Assert.Single(blocks, b => b.GetProperty("task").GetProperty("id").GetGuid() == doneId);
        Assert.Equal(("Ship the Ostra contract", "deadline", true, "done"), (doneBlock.GetProperty("task").GetProperty("title").GetString(),
            doneBlock.GetProperty("blockType").GetString(), doneBlock.GetProperty("task").GetProperty("done").GetBoolean(), doneBlock.GetProperty("state").GetString()));
        Assert.Contains(doneId, plan.GetProperty("fromYou").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal(("notStarted", "started", "notStarted"), (StateOf(startedId), StateOf(trackedId), StateOf(freshId)));

        var events = days.SelectMany(d => d.GetProperty("events").EnumerateArray()).ToList();
        (string? Title, string? Url) At(DateTimeOffset start) => events.Where(e => e.GetProperty("start").GetDateTimeOffset() == start)
            .Select(e => (e.GetProperty("title").GetString(), e.GetProperty("url").GetString())).Single();
        // Meetings by title (never a link); the private calendar's and the private errand as "Personal · busy"; dropped work as busy.
        Assert.Equal(("Pipeline review", null), At(Local("13:00")));
        Assert.Equal((WorkItem.PrivateTitle, null), At(Local("15:00")));
        Assert.Equal((WorkItem.PrivateTitle, null), At(Local("15:00", -1)));
        Assert.Equal(("", null), At(Local("14:00", -1)));
        Assert.DoesNotContain(days.SelectMany(d => d.GetProperty("blocks").EnumerateArray()), b => b.GetProperty("task").ValueKind == JsonValueKind.Null && b.GetProperty("recurring").ValueKind == JsonValueKind.Null);

        // Her own plan is unchanged: no state, the errand by name.
        var own = await maya.Client.GetStringAsync("/api/week?start=2026-12-03", Ct);
        Assert.Contains("Private errand", own);
        Assert.DoesNotContain("\"state\":\"", own);
    }
}
