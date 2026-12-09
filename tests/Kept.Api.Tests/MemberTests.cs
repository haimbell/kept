using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>
/// The member screens' API: constants stay private, moves past the window need a reason and reach the manager,
/// unassigned missions go to the first claimer with room, and missed commitments get "when instead?".
/// </summary>
public sealed class MemberTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026, 9:00 in Malta (UTC+1).
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm, int day = 0) =>
        new DateTimeOffset(2026, 12, 3 + day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm));

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return response.Content.Headers.ContentLength == 0 ? default : await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<Guid> CreateAsync(HttpClient client, object body) =>
        (await Json(await client.PostAsJsonAsync("/api/tasks", body, Ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    /// <summary>A member on a team the setup manager (Dana) manages.</summary>
    private async Task<(HttpClient Client, Guid Id, HttpClient Manager)> TeamMemberAsync(string email)
    {
        factory.Clock.Set(NineLocal);
        var member = await factory.MemberAsync(email);
        var manager = await factory.ManagerAsync();
        await factory.AsOrgAsync(async (db, org) =>
        {
            var dana = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct);
            var team = new Team { OrgId = org, Name = $"Sales {email}", ManagerId = dana };
            team.Members.Add(new TeamMember { OrgId = org, TeamId = team.Id, UserId = member.Id });
            db.Teams.Add(team);
        });
        return (member.Client, member.Id, manager);
    }

    [Fact]
    public async Task Constants_are_the_owners_alone_with_no_timestamps_and_no_history()
    {
        var maya = await TeamMemberAsync("maya.constants@example.com");

        var created = await Json(await maya.Client.PostAsJsonAsync("/api/constants",
            new { name = "School pickup", days = new[] { "tuesday", "thursday" }, durationMinutes = 45, windowStart = "15:30:00", windowEnd = "16:15:00", managerSees = "busy" }, Ct), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(11, created.EnumerateObject().Count());
        Assert.Equal(["id", "name", "days", "durationMinutes", "windowStart", "windowEnd", "managerSees", "skippedOn", "moved", "note", "link"], created.EnumerateObject().Select(p => p.Name));
        Assert.Equal(4, Guid.Parse(created.GetProperty("id").GetString()!).Version);

        var mine = await maya.Client.GetFromJsonAsync<JsonElement>("/api/constants", Ct);
        Assert.Equal("School pickup", Assert.Single(mine.GetProperty("mine").EnumerateArray()).GetProperty("name").GetString());

        // The manager (an admin too) can't list, change or remove it.
        var managers = await maya.Manager.GetFromJsonAsync<JsonElement>("/api/constants", Ct);
        Assert.DoesNotContain(managers.GetProperty("mine").EnumerateArray(), c => c.GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Manager.PutAsJsonAsync($"/api/constants/{id}",
            new { name = "Peeked", days = new[] { "monday" }, durationMinutes = 30 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Manager.DeleteAsync($"/api/constants/{id}", Ct)).StatusCode);

        // The manager's capacity check on Maya's Thursday says "reshuffled", never "constant", and never the name.
        var fit = await maya.Manager.PostAsJsonAsync("/api/plan/fit", new { effortSeconds = 7 * 3600, userId = maya.Id, date = "2026-12-03", horizon = "today", rank = 90 }, Ct);
        var body = await fit.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("School pickup", body);
        Assert.DoesNotContain("\"constant\"", body);

        // Changing it leaves no trace.
        (await maya.Client.PutAsJsonAsync($"/api/constants/{id}", new { name = "School pickup", days = new[] { "thursday" }, durationMinutes = 45, windowStart = "15:30:00", windowEnd = "16:15:00", managerSees = "unnamed" }, Ct)).EnsureSuccessStatusCode();
        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal(ConstantVisibility.Unnamed, (await db.Constants.SingleAsync(c => c.Id == id, Ct)).ManagerSees);
            Assert.False(await db.PlanEvents.AnyAsync(e => e.UserId == maya.Id && e.Kind != PlanEventKind.Scheduled, Ct));
        });

        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PostAsJsonAsync("/api/constants",
            new { name = "Gym", days = new[] { "monday" }, durationMinutes = 60, windowStart = "12:00:00", windowEnd = "12:30:00" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await maya.Client.DeleteAsync($"/api/constants/{id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Skipping_a_constant_for_one_day_frees_its_room_that_day_only_and_can_be_undone()
    {
        var maya = await TeamMemberAsync("maya.skip@example.com");
        var lunch = (await Json(await maya.Client.PostAsJsonAsync("/api/constants",
            new { name = "Lunch", days = new[] { "thursday", "friday" }, durationMinutes = 45, windowStart = "12:00:00", windowEnd = "14:00:00" }, Ct), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        static bool Kept(JsonElement day, Guid id) => day.GetProperty("constants").EnumerateArray().Any(c => c.GetProperty("id").GetGuid() == id);

        Assert.True(Kept(await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct), lunch));

        var skipped = await Json(await maya.Client.PostAsJsonAsync($"/api/constants/{lunch}/skip", new { date = "2026-12-03" }, Ct), HttpStatusCode.OK);
        Assert.Equal("2026-12-03", skipped.GetProperty("skippedOn").GetString());
        Assert.False(Kept(await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct), lunch));
        Assert.True(Kept(await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-04", Ct), lunch));

        // Not a past day, not someone else's constant, and nothing in the plan's history.
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PostAsJsonAsync($"/api/constants/{lunch}/skip", new { date = "2026-12-02" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Manager.PostAsJsonAsync($"/api/constants/{lunch}/skip", new { date = "2026-12-03" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Manager.DeleteAsync($"/api/constants/{lunch}/skip", Ct)).StatusCode);

        var undone = await Json(await maya.Client.DeleteAsync($"/api/constants/{lunch}/skip", Ct), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, undone.GetProperty("skippedOn").ValueKind);
        Assert.True(Kept(await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct), lunch));
    }

    [Fact]
    public async Task A_manager_sees_a_teams_known_constant_but_a_member_sees_who_set_it()
    {
        var maya = await TeamMemberAsync("maya.teamconst@example.com");
        await factory.AsOrgAsync(async (db, org) =>
        {
            var team = await db.TeamMembers.Where(m => m.UserId == maya.Id).Select(m => m.TeamId).SingleAsync(Ct);
            db.Constants.Add(new Constant { OrgId = org, TeamId = team, Name = "Team lunch", Days = [DayOfWeek.Friday], DurationMinutes = 60, WindowStart = new(12, 30), WindowEnd = new(13, 30), ManagerSees = ConstantVisibility.Name });
        });

        var mine = await maya.Client.GetFromJsonAsync<JsonElement>("/api/constants", Ct);
        var lunch = Assert.Single(mine.GetProperty("team").EnumerateArray());
        Assert.Equal(("Team lunch", "Dana Levi"), (lunch.GetProperty("name").GetString(), lunch.GetProperty("setBy").GetString()));
    }

    [Fact]
    public async Task Moving_inside_the_window_needs_no_reason_and_past_it_needs_one_the_manager_sees()
    {
        var maya = await TeamMemberAsync("maya.move@example.com");
        var reply = await CreateAsync(maya.Client, new { title = "Reply to Lina · Brightpath", effortSeconds = 1200, minBlockMinutes = 20, targetAt = Local("12:00"), deadlineAt = Local("14:00") });
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);

        var inside = await Json(await maya.Client.PostAsJsonAsync($"/api/tasks/{reply}/move", new { start = Local("13:00") }, Ct), HttpStatusCode.OK);
        Assert.False(inside.GetProperty("pastWindow").GetBoolean());
        var day = await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);
        var block = day.GetProperty("blocks").EnumerateArray().Single(b => b.GetProperty("task").GetProperty("id").GetGuid() == reply);
        Assert.Equal((Local("13:00"), Local("13:20"), true), (block.GetProperty("start").GetDateTimeOffset(), block.GetProperty("end").GetDateTimeOffset(), block.GetProperty("pinned").GetBoolean()));

        // Monday is past the 14:00 window: a reason first.
        var noReason = await Json(await maya.Client.PostAsJsonAsync($"/api/tasks/{reply}/move", new { start = Local("10:00", 4) }, Ct), HttpStatusCode.BadRequest);
        Assert.True(noReason.GetProperty("errors").TryGetProperty("reasonCode", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PostAsJsonAsync($"/api/tasks/{reply}/move", new { start = Local("10:00", 4), reasonCode = "other" }, Ct)).StatusCode);

        var past = await Json(await maya.Client.PostAsJsonAsync($"/api/tasks/{reply}/move", new { start = Local("10:00", 4), reasonCode = "outOfOffice", note = "back Monday morning" }, Ct), HttpStatusCode.OK);
        Assert.True(past.GetProperty("pastWindow").GetBoolean());

        var panel = await maya.Client.GetFromJsonAsync<JsonElement>($"/api/tasks/{reply}/panel", Ct);
        Assert.Equal(["moved", "movedPastWindow"], panel.GetProperty("history").EnumerateArray().Where(h => h.GetProperty("byMe").GetBoolean() && h.GetProperty("kind").GetString()!.StartsWith("moved")).Select(h => h.GetProperty("kind").GetString()));
        Assert.Equal("pinned", panel.GetProperty("why").GetProperty("rule").GetString());

        var attention = await maya.Manager.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var alert = Assert.Single(attention.GetProperty("team").EnumerateArray(), t => t.GetProperty("taskId").GetGuid() == reply);
        Assert.Equal(("movedPastWindow", "outOfOffice", "back Monday morning"), (alert.GetProperty("kind").GetString(), alert.GetProperty("reasonCode").GetString(), alert.GetProperty("reason").GetString()));
        Assert.Equal(Local("10:00", 4), alert.GetProperty("after")[0].GetProperty("start").GetDateTimeOffset());

        // Seen: off the manager's list. The member's own list never shows it.
        Assert.Equal(HttpStatusCode.NoContent, (await maya.Manager.PostAsJsonAsync("/api/attention/dismiss", new { planEventId = alert.GetProperty("planEventId").GetGuid() }, Ct)).StatusCode);
        attention = await maya.Manager.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.DoesNotContain(attention.GetProperty("team").EnumerateArray(), t => t.GetProperty("taskId").GetGuid() == reply);
        Assert.Empty((await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct)).GetProperty("team").EnumerateArray());
    }

    [Fact]
    public async Task The_first_claim_with_room_wins_and_the_next_is_told_it_is_taken()
    {
        var tom = await TeamMemberAsync("tom.claim@example.com");
        var sam = await TeamMemberAsync("sam.claim@example.com");
        var signup = await CreateAsync(tom.Manager, new { title = "Signup · Lumen Labs", effortSeconds = 1800, targetAt = Local("11:00"), deadlineAt = Local("11:00", 1), unassigned = true });

        var list = await tom.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var item = Assert.Single(list.GetProperty("unassigned").EnumerateArray(), u => u.GetProperty("task").GetProperty("id").GetGuid() == signup);
        Assert.True(item.GetProperty("fit").GetProperty("fits").GetBoolean());

        var claimed = await Json(await tom.Client.PostAsync($"/api/attention/missions/{signup}/claim", null, Ct), HttpStatusCode.OK);
        Assert.NotEmpty(claimed.GetProperty("placement").EnumerateArray());
        var taken = await Json(await sam.Client.PostAsync($"/api/attention/missions/{signup}/claim", null, Ct), HttpStatusCode.Conflict);
        Assert.Equal("taken", taken.GetProperty("code").GetString());

        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal(tom.Id, (await db.WorkItems.SingleAsync(i => i.Id == signup, Ct)).OwnerId);
            Assert.True(await db.ScheduledBlocks.AnyAsync(b => b.UserId == tom.Id && b.WorkItemId == signup, Ct));
        });
    }

    [Fact]
    public async Task A_mission_past_its_deadline_can_still_be_taken_at_the_first_free_time()
    {
        var lea = await TeamMemberAsync("lea.claim@example.com");
        var reply = await CreateAsync(lea.Manager, new { title = "Reply to Michael · Hotmail", effortSeconds = 1800, targetAt = Local("10:00"), deadlineAt = Local("11:00"), unassigned = true });
        factory.Clock.Set(Local("13:00").ToUniversalTime());

        // Nothing is left before 11:00, so the check looks from now instead of saying "no room" for good.
        var list = await lea.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var item = Assert.Single(list.GetProperty("unassigned").EnumerateArray(), u => u.GetProperty("task").GetProperty("id").GetGuid() == reply);
        Assert.True(item.GetProperty("fit").GetProperty("fits").GetBoolean());
        Assert.True(item.GetProperty("fit").GetProperty("placement")[0].GetProperty("start").GetDateTimeOffset() >= Local("13:00"));

        var claimed = await Json(await lea.Client.PostAsync($"/api/attention/missions/{reply}/claim", null, Ct), HttpStatusCode.OK);
        Assert.NotEmpty(claimed.GetProperty("placement").EnumerateArray());
        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal(lea.Id, (await db.WorkItems.SingleAsync(i => i.Id == reply, Ct)).OwnerId);
            Assert.True(await db.ScheduledBlocks.AnyAsync(b => b.UserId == lea.Id && b.WorkItemId == reply && b.Start >= Local("13:00"), Ct));
        });
    }

    [Fact]
    public async Task Claiming_without_room_in_the_window_is_refused_and_not_me_sets_it_aside()
    {
        var noa = await TeamMemberAsync("noa.claim@example.com");
        // Two full days of work due by noon today: nobody has room for that.
        var huge = await CreateAsync(noa.Manager, new { title = "Quarterly audit pack", effortSeconds = 16 * 3600, deadlineAt = Local("12:00"), unassigned = true });

        var refused = await Json(await noa.Client.PostAsync($"/api/attention/missions/{huge}/claim", null, Ct), HttpStatusCode.Conflict);
        Assert.Equal("noRoom", refused.GetProperty("code").GetString());
        await factory.AsOrgAsync(async (db, _) => Assert.Null((await db.WorkItems.SingleAsync(i => i.Id == huge, Ct)).OwnerId));

        var before = await noa.Client.GetFromJsonAsync<JsonElement>("/api/attention/count", Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await noa.Client.PostAsJsonAsync("/api/attention/dismiss", new { workItemId = huge }, Ct)).StatusCode);
        var after = await noa.Client.GetFromJsonAsync<JsonElement>("/api/attention/count", Ct);
        Assert.Equal(before.GetProperty("unassigned").GetInt32() - 1, after.GetProperty("unassigned").GetInt32());
    }

    [Fact]
    public async Task A_task_to_accept_becomes_a_commitment_and_a_missed_one_asks_when_instead()
    {
        var maya = await TeamMemberAsync("maya.commit@example.com");
        var report = await CreateAsync(maya.Manager, new { title = "Q1 partner report draft", managerEffortSeconds = 3 * 3600, ownerId = maya.Id, splittable = true, minBlockMinutes = 60 });

        var list = await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var offer = Assert.Single(list.GetProperty("toAccept").EnumerateArray());
        Assert.Equal(("Dana Levi", report), (offer.GetProperty("from").GetString(), offer.GetProperty("task").GetProperty("id").GetGuid()));

        await Json(await maya.Client.PostAsJsonAsync($"/api/tasks/{report}/commit", new { dueAt = Local("12:00", 1), estimateSeconds = 4 * 3600 }, Ct), HttpStatusCode.OK);
        list = await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Empty(list.GetProperty("toAccept").EnumerateArray());
        Assert.Contains(list.GetProperty("handledToday").EnumerateArray(), h => h.GetProperty("kind").GetString() == "committed");

        // Friday afternoon, still not done: missed.
        factory.Clock.Set(Local("15:00", 1).ToUniversalTime());
        list = await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var missed = Assert.Single(list.GetProperty("missed").EnumerateArray());
        var commitment = missed.GetProperty("commitmentId").GetGuid();

        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PostAsJsonAsync($"/api/commitments/{commitment}/reschedule", new { dueAt = Local("12:00", 4) }, Ct)).StatusCode);
        await Json(await maya.Client.PostAsJsonAsync($"/api/commitments/{commitment}/reschedule", new { dueAt = Local("12:00", 4), note = "The partner data came late" }, Ct), HttpStatusCode.OK);

        list = await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Empty(list.GetProperty("missed").EnumerateArray());
        var manager = await maya.Manager.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Contains(manager.GetProperty("team").EnumerateArray(), t => t.GetProperty("kind").GetString() == "missed" && t.GetProperty("reason").GetString() == "The partner data came late");
        factory.Clock.Set(NineLocal);
    }

    [Fact]
    public async Task A_missed_commitment_kept_in_the_plan_says_where_and_confirming_that_time_clears_it()
    {
        var maya = await TeamMemberAsync("maya.moved@example.com");
        // Needed by Monday; Maya says she'll have it by 10:00 today.
        var item = await CreateAsync(maya.Manager, new { title = "Initech follow-up", managerEffortSeconds = 3600, ownerId = maya.Id, deadlineAt = Local("17:00", 4) });
        await Json(await maya.Client.PostAsJsonAsync($"/api/tasks/{item}/commit", new { dueAt = Local("10:00"), estimateSeconds = 3600 }, Ct), HttpStatusCode.OK);

        // 11:00 and not done: the commitment lapsed, and the replan has already put the work later today.
        factory.Clock.Set(Local("11:00").ToUniversalTime());
        (await maya.Client.PostAsJsonAsync("/api/plan/replan", new { }, Ct)).EnsureSuccessStatusCode();
        var list = await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var missed = Assert.Single(list.GetProperty("missed").EnumerateArray());
        var placed = missed.GetProperty("placed").EnumerateArray().Select(p => (Start: p.GetProperty("start").GetDateTimeOffset(), End: p.GetProperty("end").GetDateTimeOffset())).ToList();
        Assert.NotEmpty(placed);
        Assert.True(placed[0].Start >= Local("11:00"));
        // Already placed: no dry run for it.
        Assert.Equal(JsonValueKind.Null, missed.GetProperty("fit").ValueKind);

        // Confirm: the new commitment is due when the placed work ends; inside Monday's window, no reason needed.
        var commitment = missed.GetProperty("commitmentId").GetGuid();
        await Json(await maya.Client.PostAsJsonAsync($"/api/commitments/{commitment}/reschedule", new { dueAt = placed[^1].End }, Ct), HttpStatusCode.OK);

        list = await maya.Client.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Empty(list.GetProperty("missed").EnumerateArray());
        await factory.AsOrgAsync(async (db, _) =>
        {
            var open = await db.Commitments.SingleAsync(c => c.WorkItemId == item && c.State == CommitmentState.Open, Ct);
            Assert.Equal(placed[^1].End, open.DueAt);
            Assert.Equal(CommitmentState.Missed, (await db.Commitments.SingleAsync(c => c.Id == commitment, Ct)).State);
        });
        factory.Clock.Set(NineLocal);
    }

    [Fact]
    public async Task Start_done_and_not_done_keep_the_plan_and_the_commitment_honest()
    {
        var maya = await TeamMemberAsync("maya.do@example.com");
        var research = await CreateAsync(maya.Client, new { title = "Research pricing options", effortSeconds = 3600, minBlockMinutes = 60 });
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);

        factory.Clock.Set(NineLocal.AddMinutes(10));
        await Json(await maya.Client.PostAsync($"/api/tasks/{research}/start", null, Ct), HttpStatusCode.OK);
        Assert.NotEqual(JsonValueKind.Null, (await maya.Client.GetFromJsonAsync<JsonElement>($"/api/tasks/{research}/panel", Ct)).GetProperty("startedAt").ValueKind);

        await Json(await maya.Client.PostAsync($"/api/tasks/{research}/not-done", null, Ct), HttpStatusCode.OK);
        var day = await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);
        var block = day.GetProperty("blocks").EnumerateArray().Single(b => b.GetProperty("task").ValueKind == JsonValueKind.Object && b.GetProperty("task").GetProperty("id").GetGuid() == research);
        Assert.True(block.GetProperty("start").GetDateTimeOffset() >= Local("10:00"));

        await Json(await maya.Client.PostAsync($"/api/tasks/{research}/done", null, Ct), HttpStatusCode.OK);
        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal(WorkStatus.Done, (await db.WorkItems.SingleAsync(i => i.Id == research, Ct)).Status);
            Assert.False(await db.TimeEntries.AnyAsync(e => e.WorkItemId == research && e.End == null, Ct));
        });
        factory.Clock.Set(NineLocal);
    }

    [Fact]
    public async Task Working_hours_and_context_switch_costs_are_your_own()
    {
        var maya = await TeamMemberAsync("maya.hours@example.com");
        var hours = await maya.Client.GetFromJsonAsync<JsonElement>("/api/working-hours", Ct);
        Assert.True(hours.GetProperty("isDefault").GetBoolean());

        var periods = new[] { "sunday", "monday", "tuesday", "wednesday", "thursday" }.Select(d => new { day = d, start = "08:30:00", end = "16:30:00" }).ToArray();
        var saved = await Json(await maya.Client.PutAsJsonAsync("/api/working-hours", new { periods }, Ct), HttpStatusCode.OK);
        Assert.Equal(5, saved.GetProperty("periods").GetArrayLength());
        // Loaded as an entity, the hours are exactly what was saved: no default Monday to Friday added on top.
        await factory.AsOrgAsync(async (db, _) =>
        {
            var loaded = await db.WorkingHours.AsNoTracking().SingleAsync(h => h.UserId == maya.Id, Ct);
            Assert.Equal([DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday], loaded.Periods.Select(p => p.Day).ToArray());
        });
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PutAsJsonAsync("/api/working-hours", new { periods = new[] { new { day = "monday", start = "12:00:00", end = "09:00:00" } } }, Ct)).StatusCode);

        Guid email = default;
        await factory.AsOrgAsync((db, org) =>
        {
            var context = new Context { OrgId = org, Name = $"Email {Guid.NewGuid():N}", SwitchCostMinutes = 10 };
            db.Contexts.Add(context);
            email = context.Id;
            return Task.CompletedTask;
        });
        var mine = await Json(await maya.Client.PutAsJsonAsync($"/api/contexts/{email}/mine", new { switchCostMinutes = 4 }, Ct), HttpStatusCode.OK);
        Assert.Equal(4, mine.GetProperty("mySwitchCostMinutes").GetInt32());
        var others = await maya.Manager.GetFromJsonAsync<JsonElement>("/api/contexts", Ct);
        Assert.Equal(JsonValueKind.Null, others.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == email).GetProperty("mySwitchCostMinutes").ValueKind);
    }
}
