using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Routines;
using Kept.Core.Organisations;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Routines;

/// <summary>
/// Routines: one task per cycle on the day it appears in the owner's zone (month lengths, no duplicates, paused and
/// stopped make none), who may set one up and change it, and accepting a manager's routine once.
/// </summary>
public sealed class RoutineTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A local time in a zone.</summary>
    private static DateTimeOffset At(string zone, int year, int month, int day, string hhmm)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var local = new DateTime(year, month, day).Add(TimeSpan.Parse(hhmm));
        return new DateTimeOffset(local, tz.GetUtcOffset(local)).ToUniversalTime();
    }

    private const string Malta = "Europe/Malta";
    private const string Jerusalem = "Asia/Jerusalem";

    private Task TickAsync() => InOrgAsync((sp, _) => sp.GetRequiredService<RoutineService>().TickAsync(Ct));

    private async Task InOrgAsync(Func<IServiceProvider, KeptDbContext, Task> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId))
        {
            await work(scope.ServiceProvider, db);
        }
    }

    private async Task<List<WorkItem>> CyclesAsync(Guid routineId)
    {
        var list = new List<WorkItem>();
        await InOrgAsync(async (_, db) => list = await db.WorkItems.AsNoTracking().Where(i => i.RoutineId == routineId).OrderBy(i => i.RoutineDue).ToListAsync(Ct));
        return list;
    }

    private async Task<List<Commitment>> CommitmentsAsync(Guid taskId)
    {
        var list = new List<Commitment>();
        await InOrgAsync(async (_, db) => list = await db.Commitments.AsNoTracking().Where(c => c.WorkItemId == taskId).ToListAsync(Ct));
        return list;
    }

    private Task ZoneAsync(Guid userId, string zone) => InOrgAsync((_, db) => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TimeZone, zone), Ct));

    /// <summary>A signed-in manager who is not an admin: they manage only their own team.</summary>
    private async Task<(HttpClient Client, Guid Id)> ManagerOnlyAsync(string email)
    {
        await factory.ManagerAsync();
        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var org = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.FirstAsync(Ct);
            var user = new KeptUser { OrgId = org.Id, UserName = email, Email = email, DisplayName = email, Language = "en", TimeZone = Malta };
            Assert.True((await users.CreateAsync(user, TestPeople.Password)).Succeeded);
            await users.AddToRolesAsync(user, [Roles.Manager, Roles.Member]);
            id = user.Id;
        }

        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return (client, id);
    }

    private async Task TeamAsync(string name, Guid managerId, params Guid[] members)
    {
        var admin = await factory.ManagerAsync();
        var created = await admin.PostAsJsonAsync("/api/teams", new { name, managerId }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/teams/{id}/members", new { userIds = members }, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/routines", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    /// <summary>Signs in again: a month on the test clock outlives the session cookie.</summary>
    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task WeekAsync(HttpClient client, string zone, params string[] days)
    {
        var week = new { days, start = "09:00", end = "17:00", timeZone = zone, language = "en", recurring = Array.Empty<object>() };
        (await client.PutAsJsonAsync("/api/setup/week", week, Ct)).EnsureSuccessStatusCode();
    }

    private async Task<Routine> StoredAsync(Guid id)
    {
        Routine? routine = null;
        await InOrgAsync(async (_, db) => routine = await db.Routines.AsNoTracking().SingleAsync(r => r.Id == id, Ct));
        return routine!;
    }

    private static Guid Id(JsonElement routine) => routine.GetProperty("id").GetGuid();

    [Fact]
    public async Task A_monthly_routine_makes_one_task_per_cycle_through_short_months()
    {
        factory.Clock.Set(At(Malta, 2028, 1, 20, "10:00"));
        var (ivy, ivyId) = await factory.MemberAsync("ivy.routine@example.com");
        var routine = await CreateAsync(ivy, new { title = "Close the month's books", cadence = "monthly", dayOfMonth = 31, leadDays = 2, effortMinutes = 90 });
        Assert.Equal("active", routine.GetProperty("state").GetString());
        Assert.Equal("2028-01-31", routine.GetProperty("nextDue").GetString());
        Assert.Equal("2028-01-29", routine.GetProperty("nextAppears").GetString());
        Assert.Empty(await CyclesAsync(Id(routine)));

        // The task appears on the 29th in Malta, not a minute before.
        factory.Clock.Set(At(Malta, 2028, 1, 28, "23:50"));
        await TickAsync();
        Assert.Empty(await CyclesAsync(Id(routine)));

        factory.Clock.Set(At(Malta, 2028, 1, 29, "00:05"));
        await TickAsync();
        await TickAsync();
        var january = Assert.Single(await CyclesAsync(Id(routine)));
        Assert.Equal(new DateOnly(2028, 1, 31), january.RoutineDue);
        Assert.Equal(At(Malta, 2028, 1, 31, "17:00"), january.DeadlineAt);
        Assert.Equal(TimeClass.DeadlineBound, january.TimeClass);
        Assert.Equal(90 * 60, january.EffortSeconds);
        Assert.Null(january.ManagerEffortSeconds);
        Assert.Equal((ivyId, ivyId), (january.OwnerId!.Value, january.CreatedById));
        // Your own routine is your commitment: it is kept or missed like any other.
        var commitment = Assert.Single(await CommitmentsAsync(january.Id));
        Assert.Equal((CommitmentState.Open, january.DeadlineAt!.Value, ivyId), (commitment.State, commitment.DueAt, commitment.CommittedById));

        // Done early: the next tick doesn't bring the same cycle back.
        (await ivy.PostAsJsonAsync($"/api/tasks/{january.Id}/status", new { status = "done" }, Ct)).EnsureSuccessStatusCode();
        factory.Clock.Set(At(Malta, 2028, 1, 30, "09:00"));
        await TickAsync();
        Assert.Single(await CyclesAsync(Id(routine)));

        // February 2028 has 29 days: due the 29th (a Tuesday), appearing the 27th.
        factory.Clock.Set(At(Malta, 2028, 2, 26, "12:00"));
        await TickAsync();
        Assert.Single(await CyclesAsync(Id(routine)));
        factory.Clock.Set(At(Malta, 2028, 2, 27, "08:00"));
        await TickAsync();
        await TickAsync();
        var cycles = await CyclesAsync(Id(routine));
        Assert.Equal([new DateOnly(2028, 1, 31), new DateOnly(2028, 2, 29)], cycles.Select(c => c.RoutineDue!.Value));

        ivy = await SignInAsync("ivy.routine@example.com");
        var mine = await ivy.GetFromJsonAsync<JsonElement>("/api/routines", Ct);
        var shown = Assert.Single(mine.EnumerateArray());
        Assert.True(shown.GetProperty("canChange").GetBoolean());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("from").ValueKind);
        Assert.Equal(["2028-02-29:open", "2028-01-31:done"],
            shown.GetProperty("cycles").EnumerateArray().Select(c => $"{c.GetProperty("due").GetString()}:{c.GetProperty("outcome").GetString()}"));
        Assert.Equal("2028-02-29", shown.GetProperty("nextDue").GetString());
    }

    [Fact]
    public async Task Cycles_follow_the_owners_time_zone_and_are_never_made_late()
    {
        // Signed in at the test's own time: another test may have left the clock later than this.
        factory.Clock.Set(At(Malta, 2027, 3, 1, "10:00"));
        var (yael, yaelId) = await factory.MemberAsync("yael.routine@example.com");
        await ZoneAsync(yaelId, Jerusalem);
        var (mark, _) = await factory.MemberAsync("mark.routine@example.com");
        var hers = Id(await CreateAsync(yael, new { title = "VAT report", cadence = "monthly", dayOfMonth = 10, leadDays = 0, effortMinutes = 60 }));
        var his = Id(await CreateAsync(mark, new { title = "VAT report", cadence = "monthly", dayOfMonth = 10, leadDays = 0, effortMinutes = 60 }));

        // 00:30 on the 10th in Jerusalem is still the 9th in Malta.
        factory.Clock.Set(At(Jerusalem, 2027, 3, 10, "00:30"));
        await TickAsync();
        var task = Assert.Single(await CyclesAsync(hers));
        Assert.Equal(At(Jerusalem, 2027, 3, 10, "17:00"), task.DeadlineAt);
        Assert.Empty(await CyclesAsync(his));

        // Set up after the due time on the due day: this cycle is skipped, the next one is April's.
        factory.Clock.Set(At(Malta, 2027, 3, 10, "18:00"));
        var late = await CreateAsync(mark, new { title = "Bank reconciliation", cadence = "monthly", dayOfMonth = 10, leadDays = 0, effortMinutes = 30 });
        await TickAsync();
        Assert.Empty(await CyclesAsync(Id(late)));
        Assert.Empty(await CyclesAsync(his));
        // 10 April 2027 is a Saturday: due the Monday after.
        Assert.Equal("2027-04-12", late.GetProperty("nextDue").GetString());
    }

    [Fact]
    public async Task Paused_and_stopped_routines_make_no_tasks()
    {
        // Wednesday 5 May 2027.
        factory.Clock.Set(At(Malta, 2027, 5, 5, "09:00"));
        var (noa, _) = await factory.MemberAsync("noa.routine@example.com");
        var routine = Id(await CreateAsync(noa, new { title = "Pipeline report", cadence = "weekly", weekday = "friday", leadDays = 1, effortMinutes = 45 }));
        Assert.Equal(HttpStatusCode.OK, (await noa.PostAsync($"/api/routines/{routine}/pause", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await noa.PostAsync($"/api/routines/{routine}/pause", null, Ct)).StatusCode);

        factory.Clock.Set(At(Malta, 2027, 5, 6, "09:00"));
        await TickAsync();
        Assert.Empty(await CyclesAsync(routine));

        // Resumed inside the window: this Friday's task appears straight away.
        var resumed = await noa.PostAsync($"/api/routines/{routine}/resume", null, Ct);
        Assert.Equal("active", (await resumed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("state").GetString());
        Assert.Equal(new DateOnly(2027, 5, 7), Assert.Single(await CyclesAsync(routine)).RoutineDue);

        Assert.Equal(HttpStatusCode.OK, (await noa.DeleteAsync($"/api/routines/{routine}", Ct)).StatusCode);
        factory.Clock.Set(At(Malta, 2027, 5, 13, "09:00"));
        await TickAsync();
        Assert.Single(await CyclesAsync(routine));
        Assert.Empty((await noa.GetFromJsonAsync<JsonElement>("/api/routines", Ct)).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await noa.PutAsJsonAsync($"/api/routines/{routine}", new { title = "x", cadence = "weekly", weekday = "friday", effortMinutes = 45 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Changing_the_due_day_moves_the_open_cycle_instead_of_adding_a_second_task()
    {
        factory.Clock.Set(At(Malta, 2027, 10, 1, "09:00"));
        var (sam, _) = await factory.MemberAsync("sam.routine@example.com");
        var routine = Id(await CreateAsync(sam, new { title = "Payroll inputs", cadence = "monthly", dayOfMonth = 4, leadDays = 5, effortMinutes = 60 }));
        Assert.Equal(new DateOnly(2027, 10, 4), Assert.Single(await CyclesAsync(routine)).RoutineDue);

        var edited = await sam.PutAsJsonAsync($"/api/routines/{routine}", new { title = "Payroll inputs to the bureau", cadence = "monthly", dayOfMonth = 6, leadDays = 5, effortMinutes = 75 }, Ct);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var task = Assert.Single(await CyclesAsync(routine));
        Assert.Equal((new DateOnly(2027, 10, 6), "Payroll inputs to the bureau", 75 * 60), (task.RoutineDue!.Value, task.Title, task.EffortSeconds!.Value));
        Assert.Equal(At(Malta, 2027, 10, 6, "17:00"), task.DeadlineAt);
        Assert.Equal(task.DeadlineAt, Assert.Single(await CommitmentsAsync(task.Id)).DueAt);
        await TickAsync();
        Assert.Single(await CyclesAsync(routine));
    }

    [Fact]
    public async Task Managers_set_up_routines_only_for_their_reports_and_only_the_creator_changes_one()
    {
        factory.Clock.Set(At(Malta, 2027, 6, 1, "09:00"));
        var (oren, orenId) = await ManagerOnlyAsync("oren.routine@example.com");
        var (lea, leaId) = await factory.MemberAsync("lea.routine@example.com");
        var (tom, tomId) = await factory.MemberAsync("tom.routine@example.com");
        await TeamAsync("Partners (routines)", orenId, leaId);

        var body = new { title = "Issue invoices to all clients", cadence = "monthly", dayOfMonth = 3, effortMinutes = 180, ownerId = leaId };
        var routine = await CreateAsync(oren, body);
        Assert.Equal("proposed", routine.GetProperty("state").GetString());
        Assert.Equal(3, routine.GetProperty("leadDays").GetInt32()); // the monthly default
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.PostAsJsonAsync("/api/routines", body with { ownerId = tomId }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lea.PostAsJsonAsync("/api/routines", body with { ownerId = tomId }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await oren.PostAsJsonAsync("/api/routines", body with { ownerId = Guid.NewGuid() }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await oren.PostAsJsonAsync("/api/routines", new { title = "Bad", cadence = "monthly", dayOfMonth = 32, effortMinutes = 60 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await oren.PostAsJsonAsync("/api/routines", new { title = "Bad", cadence = "weekly", weekday = "monday", leadDays = 7, effortMinutes = 60 }, Ct)).StatusCode);

        // Lea sees it, from Oren, but can't edit, pause or remove it; Tom can't even find it.
        var id = Id(routine);
        var leas = Assert.Single((await lea.GetFromJsonAsync<JsonElement>("/api/routines", Ct)).EnumerateArray());
        Assert.False(leas.GetProperty("canChange").GetBoolean());
        Assert.Equal("oren.routine@example.com", leas.GetProperty("from").GetString());
        var edit = new { title = "Issue invoices", cadence = "monthly", dayOfMonth = 5, effortMinutes = 120 };
        Assert.Equal(HttpStatusCode.Forbidden, (await lea.PutAsJsonAsync($"/api/routines/{id}", edit, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lea.PostAsync($"/api/routines/{id}/pause", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lea.DeleteAsync($"/api/routines/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tom.PutAsJsonAsync($"/api/routines/{id}", edit, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tom.DeleteAsync($"/api/routines/{id}", Ct)).StatusCode);

        // Oren sees it on Lea's page and changes it.
        var onPage = Assert.Single((await oren.GetFromJsonAsync<JsonElement>($"/api/people/{leaId}/routines", Ct)).EnumerateArray());
        Assert.True(onPage.GetProperty("canChange").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await oren.GetAsync($"/api/people/{tomId}/routines", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tom.GetAsync($"/api/people/{leaId}/routines", Ct)).StatusCode);
        var edited = await oren.PutAsJsonAsync($"/api/routines/{id}", edit, Ct);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(5, (await edited.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("dayOfMonth").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await oren.PostAsync($"/api/routines/{id}/pause", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await oren.DeleteAsync($"/api/routines/{id}", Ct)).StatusCode);
        Assert.Empty((await lea.GetFromJsonAsync<JsonElement>("/api/routines", Ct)).EnumerateArray());
    }

    [Fact]
    public async Task The_owners_managers_and_admins_change_a_routine_but_not_the_owner_nor_another_teams_manager()
    {
        factory.Clock.Set(At(Malta, 2027, 6, 1, "09:00"));
        var (gil, gilId) = await ManagerOnlyAsync("gil.routine@example.com");
        var (hana, hanaId) = await ManagerOnlyAsync("hana.routine@example.com");
        var (uri, uriId) = await ManagerOnlyAsync("uri.routine@example.com");
        var (dor, dorId) = await factory.MemberAsync("dor.routine@example.com");
        var (_, otherId) = await factory.MemberAsync("other.routine@example.com");
        await TeamAsync("Ops (routines)", gilId, dorId);
        await TeamAsync("Projects (routines)", hanaId, dorId);
        await TeamAsync("Elsewhere (routines)", uriId, otherId);
        var admin = await factory.ManagerAsync();

        var routine = Id(await CreateAsync(gil, new { title = "Stock count", cadence = "monthly", dayOfMonth = 20, effortMinutes = 60, ownerId = dorId }));
        var edit = new { title = "Stock count, both sites", cadence = "monthly", dayOfMonth = 21, effortMinutes = 90 };

        // Hana manages another team Dor is in: she may change it, and sees she may.
        Assert.True(Assert.Single((await hana.GetFromJsonAsync<JsonElement>($"/api/people/{dorId}/routines", Ct)).EnumerateArray()).GetProperty("canChange").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await hana.PutAsJsonAsync($"/api/routines/{routine}", edit, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await hana.PostAsync($"/api/routines/{routine}/pause", null, Ct)).StatusCode);
        // An admin too.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/routines/{routine}/resume", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/routines/{routine}", edit with { effortMinutes = 120 }, Ct)).StatusCode);
        // Uri manages a team Dor isn't in: Dor's routines aren't his to see.
        Assert.Equal(HttpStatusCode.NotFound, (await uri.PutAsJsonAsync($"/api/routines/{routine}", edit, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await uri.PostAsync($"/api/routines/{routine}/pause", null, Ct)).StatusCode);
        // Dor only answers it.
        Assert.False(Assert.Single((await dor.GetFromJsonAsync<JsonElement>("/api/routines", Ct)).EnumerateArray()).GetProperty("canChange").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await dor.PutAsJsonAsync($"/api/routines/{routine}", edit, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dor.PostAsync($"/api/routines/{routine}/pause", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dor.DeleteAsync($"/api/routines/{routine}", Ct)).StatusCode);

        // His own routine he changes himself.
        var own = Id(await CreateAsync(dor, new { title = "Timesheet", cadence = "weekly", weekday = "friday", effortMinutes = 15 }));
        Assert.Equal(HttpStatusCode.OK, (await dor.PostAsync($"/api/routines/{own}/pause", null, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await hana.DeleteAsync($"/api/routines/{routine}", Ct)).StatusCode);
        var stored = await StoredAsync(routine);
        Assert.Equal((RoutineState.Stopped, 120, 21), (stored.State, stored.EffortMinutes, stored.DayOfMonth!.Value));
    }

    [Fact]
    public async Task A_due_day_off_the_owners_week_moves_to_their_next_working_day_and_stays_one_cycle()
    {
        // Saturday 4 December 2027: off for both weeks, so it moves to Sunday the 5th (Sunday to Thursday) or Monday the 6th.
        factory.Clock.Set(At(Malta, 2027, 12, 1, "09:00"));
        var (sunThu, sunThuId) = await factory.MemberAsync("sunthu.routine@example.com");
        var (monFri, _) = await factory.MemberAsync("monfri.routine@example.com");
        await WeekAsync(sunThu, Jerusalem, "sunday", "monday", "tuesday", "wednesday", "thursday");
        await WeekAsync(monFri, Malta, "monday", "tuesday", "wednesday", "thursday", "friday");
        var body = new { title = "Supplier statements", cadence = "monthly", dayOfMonth = 4, leadDays = 2, effortMinutes = 60 };
        var early = Id(await CreateAsync(sunThu, body));
        var late = Id(await CreateAsync(monFri, body));

        // Lead days count back from the moved day: the 3rd (Sunday to Thursday), the 4th (Monday to Friday).
        factory.Clock.Set(At(Jerusalem, 2027, 12, 2, "23:30"));
        await TickAsync();
        Assert.Empty(await CyclesAsync(early));
        factory.Clock.Set(At(Jerusalem, 2027, 12, 3, "00:10"));
        await TickAsync();
        var hers = Assert.Single(await CyclesAsync(early));
        Assert.Equal((new DateOnly(2027, 12, 4), At(Jerusalem, 2027, 12, 5, "17:00")), (hers.RoutineDue!.Value, hers.DeadlineAt!.Value));
        Assert.Empty(await CyclesAsync(late));

        factory.Clock.Set(At(Malta, 2027, 12, 4, "08:00"));
        await TickAsync();
        var his = Assert.Single(await CyclesAsync(late));
        Assert.Equal((new DateOnly(2027, 12, 4), At(Malta, 2027, 12, 6, "17:00")), (his.RoutineDue!.Value, his.DeadlineAt!.Value));

        // Past the nominal day, before the moved one: still the same cycle, still one task.
        factory.Clock.Set(At(Malta, 2027, 12, 6, "09:00"));
        await TickAsync();
        Assert.Single(await CyclesAsync(early));
        Assert.Single(await CyclesAsync(late));

        // What people see is the day it is really due.
        sunThu = await SignInAsync("sunthu.routine@example.com");
        var shown = Assert.Single((await sunThu.GetFromJsonAsync<JsonElement>("/api/routines", Ct)).EnumerateArray());
        var cycle = Assert.Single(shown.GetProperty("cycles").EnumerateArray());
        Assert.Equal(("2027-12-05", "2027-12-04"), (cycle.GetProperty("due").GetString(), cycle.GetProperty("cycle").GetString()));
        Assert.Equal(sunThuId, (await StoredAsync(early)).OwnerId);
    }

    [Fact]
    public async Task A_month_end_moved_into_the_next_month_is_still_that_months_one_task()
    {
        // Friday 31 December 2027, off for a Sunday-to-Thursday week: due Sunday 2 January 2028.
        factory.Clock.Set(At(Jerusalem, 2027, 12, 20, "09:00"));
        var (tal, _) = await factory.MemberAsync("tal.routine@example.com");
        await WeekAsync(tal, Jerusalem, "sunday", "monday", "tuesday", "wednesday", "thursday");
        var created = await CreateAsync(tal, new { title = "Close the year", cadence = "monthly", dayOfMonth = 31, leadDays = 3, effortMinutes = 240 });
        Assert.Equal(("2028-01-02", "2027-12-30"), (created.GetProperty("nextDue").GetString(), created.GetProperty("nextAppears").GetString()));
        var routine = Id(created);

        foreach (var (y, m, d) in new[] { (2027, 12, 30), (2027, 12, 31), (2028, 1, 1), (2028, 1, 2), (2028, 1, 3) })
        {
            factory.Clock.Set(At(Jerusalem, y, m, d, "08:00"));
            await TickAsync();
        }

        var december = Assert.Single(await CyclesAsync(routine));
        Assert.Equal((new DateOnly(2027, 12, 31), At(Jerusalem, 2028, 1, 2, "17:00")), (december.RoutineDue!.Value, december.DeadlineAt!.Value));

        // January's cycle: Monday the 31st, a working day, appearing the 28th.
        factory.Clock.Set(At(Jerusalem, 2028, 1, 28, "08:00"));
        await TickAsync();
        await TickAsync();
        Assert.Equal([new DateOnly(2027, 12, 31), new DateOnly(2028, 1, 31)], (await CyclesAsync(routine)).Select(c => c.RoutineDue!.Value));
    }

    [Fact]
    public async Task The_person_accepts_a_managers_routine_once_and_each_cycle_then_goes_straight_into_their_plan()
    {
        factory.Clock.Set(At(Malta, 2027, 7, 2, "09:00"));
        var (dana, danaId) = await ManagerOnlyAsync("dana.routine@example.com");
        var (michael, michaelId) = await factory.MemberAsync("michael.routine@example.com");
        await TeamAsync("Finance (routines)", danaId, michaelId);

        // Due the 3rd, a Saturday, so Monday the 5th, appearing Friday the 2nd: in its window, but nothing is made before he accepts.
        var routine = Id(await CreateAsync(dana, new { title = "Issue invoices to all clients", cadence = "monthly", dayOfMonth = 3, leadDays = 3, effortMinutes = 180, ownerId = michaelId }));
        await TickAsync();
        Assert.Empty(await CyclesAsync(routine));

        var attention = await michael.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var waiting = Assert.Single(attention.GetProperty("routines").EnumerateArray());
        Assert.Equal("Issue invoices to all clients", waiting.GetProperty("title").GetString());
        Assert.Equal("dana.routine@example.com", waiting.GetProperty("from").GetString());
        Assert.Equal("2027-07-05", waiting.GetProperty("nextDue").GetString());
        Assert.Empty(attention.GetProperty("toAccept").EnumerateArray());
        var count = await michael.GetFromJsonAsync<JsonElement>("/api/attention/count", Ct);
        Assert.Equal((1, 1), (count.GetProperty("toAccept").GetInt32(), count.GetProperty("total").GetInt32()));

        // Accepting makes this cycle's task now, with his estimate and Dana's, and a commitment: nothing more to accept.
        var accepted = await michael.PostAsJsonAsync($"/api/routines/{routine}/accept", new { estimateMinutes = 120 }, Ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("active", (await accepted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("state").GetString());
        var july = Assert.Single(await CyclesAsync(routine));
        Assert.Equal((120 * 60, 180 * 60), (july.EffortSeconds, july.ManagerEffortSeconds));
        Assert.Equal(danaId, july.CreatedById);
        Assert.Single(await CommitmentsAsync(july.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await michael.PostAsJsonAsync($"/api/routines/{routine}/accept", new { }, Ct)).StatusCode);

        attention = await michael.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Empty(attention.GetProperty("routines").EnumerateArray());
        Assert.Empty(attention.GetProperty("toAccept").EnumerateArray());

        // August's cycle: the job makes it, and nothing asks him again.
        factory.Clock.Set(At(Malta, 2027, 7, 31, "08:00"));
        await TickAsync();
        Assert.Equal([new DateOnly(2027, 7, 3), new DateOnly(2027, 8, 3)], (await CyclesAsync(routine)).Select(c => c.RoutineDue!.Value));
        (michael, dana) = (await SignInAsync("michael.routine@example.com"), await SignInAsync("dana.routine@example.com"));
        count = await michael.GetFromJsonAsync<JsonElement>("/api/attention/count", Ct);
        Assert.Equal(0, count.GetProperty("toAccept").GetInt32());
        // The cycle's task can't be declined on its own: the routine was accepted.
        var august = (await CyclesAsync(routine))[1];
        Assert.Equal(HttpStatusCode.Conflict, (await michael.PostAsJsonAsync($"/api/tasks/{august.Id}/decline", new { }, Ct)).StatusCode);

        // A declined routine goes back to Dana and makes nothing.
        var other = Id(await CreateAsync(dana, new { title = "Supplier statements", cadence = "monthly", dayOfMonth = 5, effortMinutes = 60, ownerId = michaelId }));
        // Only Michael answers it.
        Assert.Equal(HttpStatusCode.NotFound, (await dana.PostAsJsonAsync($"/api/routines/{other}/accept", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await michael.PostAsync($"/api/routines/{other}/decline", null, Ct)).StatusCode);
        await TickAsync();
        Assert.Empty(await CyclesAsync(other));
        var onPage = (await dana.GetFromJsonAsync<JsonElement>($"/api/people/{michaelId}/routines", Ct)).EnumerateArray().ToList();
        Assert.Equal(["active", "declined"], onPage.Select(r => r.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task Weekly_time_budgets_from_setup_are_unchanged_and_the_job_runner_runs_routines()
    {
        factory.Clock.Set(At(Malta, 2027, 9, 6, "09:00"));
        var (ruth, _) = await factory.MemberAsync("ruth.routine@example.com");
        var week = new { days = new[] { "monday", "tuesday", "wednesday", "thursday", "friday" }, start = "09:00", end = "17:00", timeZone = Malta, language = "en",
            recurring = new[] { new { title = "Client email", minHours = 3m, maxHours = 6m } } };
        (await ruth.PutAsJsonAsync("/api/setup/week", week, Ct)).EnsureSuccessStatusCode();
        var routine = Id(await CreateAsync(ruth, new { title = "Timesheet", cadence = "weekly", weekday = "friday", leadDays = 0, effortMinutes = 15 }));

        var budgets = await ruth.GetFromJsonAsync<JsonElement>("/api/recurring", Ct);
        Assert.Equal(["Client email"], budgets.EnumerateArray().Select(b => b.GetProperty("title").GetString()));
        var setup = await ruth.GetFromJsonAsync<JsonElement>("/api/setup/week", Ct);
        Assert.Equal(["Client email"], setup.GetProperty("recurring").EnumerateArray().Select(b => b.GetProperty("title").GetString()));

        // Friday morning: the background runner's routines job makes the task.
        factory.Clock.Set(At(Malta, 2027, 9, 10, "08:00"));
        await factory.Services.GetRequiredService<Kept.Api.Sources.Sync.SyncService>().RunDueAsync(Ct);
        Assert.Equal(new DateOnly(2027, 9, 10), Assert.Single(await CyclesAsync(routine)).RoutineDue);
    }
}
