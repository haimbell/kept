using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Organisations;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Routines;

/// <summary>
/// The routine tools, the main way managers set routines up: "add a monthly routine for Michael to issue invoices to all
/// clients by the 3rd". Answers say what was set up, when the first task appears and is due, and who must accept it.
/// </summary>
public sealed class RoutineMcpTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Monday 29 November 2027, 9:00 in Malta (UTC+1).
    private static readonly DateTimeOffset MondayNine = new(2027, 11, 29, 8, 0, 0, TimeSpan.Zero);

    private async Task<(HttpClient Client, Guid Id)> ManagerOnlyAsync(string email, string name)
    {
        await factory.ManagerAsync();
        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var org = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.FirstAsync(Ct);
            var user = new KeptUser { OrgId = org.Id, UserName = email, Email = email, DisplayName = name, Language = "en", TimeZone = "Europe/Malta" };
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
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/teams/{id}/members", new { userIds = members }, Ct)).EnsureSuccessStatusCode();
    }

    private async Task<T> InOrgAsync<T>(Func<KeptDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId))
        {
            return await work(db);
        }
    }

    [Fact]
    public async Task A_manager_gives_a_report_a_monthly_routine_and_the_report_accepts_it_once()
    {
        factory.Clock.Set(MondayNine);
        var (dana, danaId) = await ManagerOnlyAsync("dana.mcp-routine@example.com", "Dana");
        var (michael, michaelId) = await factory.MemberAsync("michael.mcp-routine@example.com");
        var (tom, _) = await factory.MemberAsync("tom.mcp-routine@example.com");
        await TeamAsync("Finance (MCP routines)", danaId, michaelId);

        await using var mcp = await factory.McpAsync(await dana.TokenAsync());
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "add_routine", "list_routines", "update_routine", "accept_routine" }, tools);

        var (added, error) = await mcp.CallAsync("add_routine", new
        {
            title = "Issue invoices to all clients", due_day = "3rd", effort_minutes = 180, lead_days = 5, person = "michael.mcp-routine@example.com",
        });
        Assert.False(error, added);
        Assert.Equal(
            "Set up the routine \"Issue invoices to all clients\" for michael.mcp-routine@example.com: every month by the 3rd, 3 hours each time. "
            + "Each task appears 5 days before it's due. michael.mcp-routine@example.com needs to accept it once in Kept; after that each cycle's task goes "
            + "straight into their plan. Once accepted, the first task appears today, due Friday 3 December.",
            added);
        var routine = await InOrgAsync(db => db.Routines.AsNoTracking().SingleAsync(r => r.OwnerId == michaelId, Ct));
        Assert.Equal((Cadence.Monthly, 3, 5, 180, RoutineState.Proposed, danaId), (routine.Cadence, routine.DayOfMonth!.Value, routine.LeadDays, routine.EffortMinutes, routine.State, routine.CreatedById));

        // Only for the people she manages.
        var (notHers, notHersError) = await mcp.CallAsync("add_routine", new { title = "Expenses", due_day = "5", effort_minutes = 30, person = "tom.mcp-routine@example.com" });
        Assert.True(notHersError);
        Assert.Contains("only for yourself and the people you manage", notHers);

        var (listed, _) = await mcp.CallAsync("list_routines", new { person = "michael.mcp-routine@example.com" });
        Assert.Contains("\"Issue invoices to all clients\": every month by the 3rd, 3 hours.", listed);
        Assert.Contains("Waiting for michael.mcp-routine@example.com to accept it.", listed);

        // Michael, through his own chatbot: he can't change it, and accepts it once.
        await using var his = await factory.McpAsync(await michael.TokenAsync());
        var (mine, _) = await his.CallAsync("list_routines");
        Assert.Contains("from Dana", mine);
        Assert.Contains("Waiting for you to accept it.", mine);
        var (cantPause, cantPauseError) = await his.CallAsync("update_routine", new { routine = "invoices", status = "paused" });
        Assert.True(cantPauseError);
        Assert.EndsWith("Only Dana or your manager can change \"Issue invoices to all clients\": it was set up for you.", cantPause);

        var (accepted, acceptError) = await his.CallAsync("accept_routine", new { routine = "invoices", estimate_minutes = 150 });
        Assert.False(acceptError, accepted);
        Assert.StartsWith("Accepted \"Issue invoices to all clients\". From now on each cycle's task goes straight into your plan. Next due Friday 3 December.", accepted);
        Assert.Contains("This cycle's task is in your plan:", accepted);
        var task = await InOrgAsync(db => db.WorkItems.AsNoTracking().SingleAsync(i => i.RoutineId == routine.Id, Ct));
        Assert.Equal((150 * 60, 180 * 60, new DateOnly(2027, 12, 3)), (task.EffortSeconds!.Value, task.ManagerEffortSeconds!.Value, task.RoutineDue!.Value));
        var (again, againError) = await his.CallAsync("accept_routine", new { routine = "invoices" });
        Assert.True(againError);
        Assert.EndsWith("\"Issue invoices to all clients\" isn't waiting for you to accept it.", again);

        // Dana pauses and moves it; Tom's chatbot can't find it at all.
        var (paused, _) = await mcp.CallAsync("update_routine", new { routine = "invoices", status = "paused" });
        Assert.Equal("Paused \"Issue invoices to all clients\": no new tasks until it's resumed.", paused);
        var (moved, movedError) = await mcp.CallAsync("update_routine", new { routine = "invoices", due_day = "last", status = "active" });
        Assert.False(movedError, moved);
        Assert.StartsWith("Updated \"Issue invoices to all clients\": every month by the 31st (or the month's last day), 3 hours each time.", moved);
        Assert.Contains("Resumed \"Issue invoices to all clients\".", moved);
        await using var toms = await factory.McpAsync(await tom.TokenAsync());
        var (hidden, hiddenError) = await toms.CallAsync("update_routine", new { routine = "invoices", status = "stopped" });
        Assert.True(hiddenError);
        Assert.EndsWith("I couldn't find a routine matching \"invoices\".", hidden);

        var (stopped, _) = await mcp.CallAsync("update_routine", new { routine = "invoices", status = "stopped" });
        Assert.StartsWith("Stopped \"Issue invoices to all clients\".", stopped);
        Assert.Equal(RoutineState.Stopped, (await InOrgAsync(db => db.Routines.AsNoTracking().SingleAsync(r => r.Id == routine.Id, Ct))).State);
    }

    [Fact]
    public async Task Anyone_adds_a_weekly_routine_for_themselves_and_it_is_in_their_plan_straight_away()
    {
        factory.Clock.Set(MondayNine);
        var (noa, noaId) = await factory.MemberAsync("noa.mcp-routine@example.com");
        await using var mcp = await factory.McpAsync(await noa.TokenAsync());

        // Due Tuesday, appearing a day before: today.
        var (added, error) = await mcp.CallAsync("add_routine", new { title = "Send the pipeline report", due_day = "tuesday", effort_minutes = 30 });
        Assert.False(error, added);
        Assert.StartsWith("Set up the routine \"Send the pipeline report\": every week by Tuesday, 30 minutes each time. Each task appears 1 day before it's due. "
            + "This cycle's task is in your plan now, due tomorrow 17:00: today", added);
        var routine = await InOrgAsync(db => db.Routines.AsNoTracking().SingleAsync(r => r.OwnerId == noaId, Ct));
        Assert.Equal((Cadence.Weekly, DayOfWeek.Tuesday, RoutineState.Active), (routine.Cadence, routine.Weekday!.Value, routine.State));

        // Not yet in its window: the answer says when it appears.
        var (later, _) = await mcp.CallAsync("add_routine", new { title = "Month-end close", due_day = "20", cadence = "monthly", lead_days = 2, effort_minutes = 240 });
        Assert.EndsWith("The first task appears Saturday 18 December, due Monday 20 December.", later);

        var (badDay, badDayError) = await mcp.CallAsync("add_routine", new { title = "Oops", due_day = "someday", effort_minutes = 30 });
        Assert.True(badDayError);
        Assert.Contains("Give the due day as a day of the month", badDay);
        var (badLead, badLeadError) = await mcp.CallAsync("add_routine", new { title = "Oops", due_day = "friday", lead_days = 9, effort_minutes = 30 });
        Assert.True(badLeadError);
        Assert.EndsWith("The task can appear 0 to 6 days before it's due.", badLead);

        var (listed, _) = await mcp.CallAsync("list_routines");
        Assert.StartsWith("2 routines:", listed);
        Assert.Contains("Due tomorrow: open.", listed);
    }

    [Fact]
    public async Task Answers_give_the_day_a_cycle_is_really_due_on_the_persons_working_week()
    {
        // Monday 20 December 2027 in Jerusalem; the 31st is a Friday, off for a Sunday-to-Thursday week.
        factory.Clock.Set(new DateTimeOffset(2027, 12, 20, 7, 0, 0, TimeSpan.Zero));
        var (avi, _) = await factory.MemberAsync("avi.mcp-routine@example.com");
        var week = new { days = new[] { "sunday", "monday", "tuesday", "wednesday", "thursday" }, start = "09:00", end = "17:00", timeZone = "Asia/Jerusalem", language = "en", recurring = Array.Empty<object>() };
        (await avi.PutAsJsonAsync("/api/setup/week", week, Ct)).EnsureSuccessStatusCode();
        await using var mcp = await factory.McpAsync(await avi.TokenAsync());

        var (added, error) = await mcp.CallAsync("add_routine", new { title = "Close the month", due_day = "last", effort_minutes = 120 });
        Assert.False(error, added);
        // Due Sunday 2 January, the next working day; its task appears three days before that.
        Assert.EndsWith("The first task appears Thursday 30 December, due Sunday 2 January.", added);
    }

    [Fact]
    public async Task Answers_come_in_hebrew()
    {
        factory.Clock.Set(MondayNine);
        var (yael, yaelId) = await factory.MemberAsync("yael.mcp-routine@example.com");
        await InOrgAsync(db => db.Users.Where(u => u.Id == yaelId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "he"), Ct));
        await using var mcp = await factory.McpAsync(await yael.TokenAsync());

        var (added, error) = await mcp.CallAsync("add_routine", new { title = "דוח מע\"מ", due_day = "15", effort_minutes = 60 });
        Assert.False(error, added);
        Assert.StartsWith("הגדרתי את השגרה \"דוח מע\"מ\": כל חודש עד ה-15 בחודש, שעה בכל פעם. כל משימה מופיעה 3 ימים לפני מועד ההגשה.", added);
        var (weekly, _) = await mcp.CallAsync("add_routine", new { title = "סיכום שבועי", due_day = "חמישי", effort_minutes = 20 });
        Assert.Contains("כל שבוע עד יום חמישי", weekly);
    }
}
