using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Attention;
using Kept.Api.Notifications;
using Kept.Api.Tests.Notifications;
using Kept.Core.Calendar;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>Work given to someone that can't be done in its time frame (#200): it stays unplaced, and whoever gave it is told once and chooses.</summary>
public sealed class DoesntFitTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private readonly PushHost _host = PushHost.For(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Malta time (UTC+1) in December 2026: Wednesday is the 2nd, the next Monday the 7th.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private static object Task(string person, string title = "Test the signup page", string? horizon = "this_week", string? deadline = null, int minutes = 20) =>
        new { title, why = "Check it on a phone; done when both forms work.", effort_minutes = minutes, person, horizon, deadline };

    private Task OffAsync(Guid user, int from, int until, CalendarEventKind kind = CalendarEventKind.Leave, string title = "Knee surgery") => factory.AsOrgAsync((db, org) =>
    {
        db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = user, Title = title, Start = L(from, "00:00"), End = L(until, "00:00"), AllDay = true, OutOfOffice = true, Kind = kind });
        return System.Threading.Tasks.Task.CompletedTask;
    });

    private Task<List<string>> BlocksAsync(string title) => factory.AsOrgAsync(async (db, _) =>
        (await db.ScheduledBlocks.AsNoTracking().Where(b => db.WorkItems.Any(i => i.Id == b.WorkItemId && i.Title == title)).OrderBy(b => b.Start).ToListAsync(Ct))
            .Select(b => b.Start.ToOffset(TimeSpan.FromHours(1)).ToString("dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)).ToList());

    private static async Task<List<JsonElement>> MissesAsync(HttpClient client, string title) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/attention", Ct)).GetProperty("doesntFit").EnumerateArray().Where(m => m.GetProperty("title").GetString() == title)];

    private Task TickAsync() => _host.AsOrgAsync((sp, _) => sp.GetRequiredService<FrameMissService>().TickAsync(Ct));

    [Fact]
    public async Task Off_for_the_rest_of_the_week_nothing_is_placed_and_the_answer_says_why_and_when()
    {
        factory.Clock.Set(L(2, "09:00"));
        var manager = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.off@example.com");
        await OffAsync(maya.Id, 2, 5);
        await using var mcp = await factory.McpAsync(await manager.TokenAsync());

        var (text, error) = await mcp.CallAsync("add_task", Task("maya.off@example.com", "Test page A"));

        Assert.False(error, text);
        Assert.Contains("maya.off@example.com is off until Monday 7 December, so \"Test page A\" can't be done this week. Plan it for Monday 7 December 9:00", text);
        Assert.DoesNotContain("surgery", text);
        Assert.Empty(await BlocksAsync("Test page A"));

        // Looking at next week doesn't quietly place it there either.
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/week?start=2026-12-07", Ct);
        Assert.Empty(await BlocksAsync("Test page A"));

        var miss = Assert.Single(await MissesAsync(manager, "Test page A"));
        Assert.Equal(("away", "2026-12-07", "thisWeek"), (miss.GetProperty("reason").GetString(), miss.GetProperty("awayUntil").GetString(), miss.GetProperty("frame").GetString()));
        Assert.DoesNotContain("surgery", miss.ToString());

        var (planned, planError) = await mcp.CallAsync("reply_to_task", new { task = "Test page A", reply = "plan_then" });
        Assert.False(planError, planned);
        Assert.Equal(["07 09:00"], await BlocksAsync("Test page A"));
        Assert.Empty(await MissesAsync(manager, "Test page A"));

        // Planning the current week again leaves it there.
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/week", Ct);
        Assert.Equal(["07 09:00"], await BlocksAsync("Test page A"));
    }

    [Fact]
    public async Task Time_off_added_later_tells_the_manager_once()
    {
        factory.Clock.Set(L(2, "09:00"));
        var manager = await factory.ManagerAsync();
        var managerId = await factory.AsOrgAsync((db, _) => db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        var noa = await factory.MemberAsync("noa.later@example.com");
        await using var mcp = await factory.McpAsync(await manager.TokenAsync());
        var endpoint = await PushHost.DeviceAsync(manager, "manager-later");
        // Today is full, so the task lands on Thursday.
        await factory.AsOrgAsync((db, org) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = noa.Id, Title = "Workshop", Start = L(2, "08:00"), End = L(2, "20:00") });
            return System.Threading.Tasks.Task.CompletedTask;
        });
        var (added, _) = await mcp.CallAsync("add_task", Task("noa.later@example.com", "Test page B"));
        Assert.Contains("Thursday", added.Replace("tomorrow", "Thursday"));
        Assert.StartsWith("03", Assert.Single(await BlocksAsync("Test page B")));
        Assert.Empty(await MissesAsync(manager, "Test page B"));

        await OffAsync(noa.Id, 3, 5);
        for (var i = 0; i < 3; i++)
        {
            await TickAsync();
            await noa.Client.GetFromJsonAsync<JsonElement>("/api/week", Ct);
            await _host.TickAsync();
            factory.Clock.Set(L(2, "09:00").AddMinutes(3 * (i + 1)));
        }

        Assert.Empty(await BlocksAsync("Test page B"));
        Assert.Single(await MissesAsync(manager, "Test page B"));
        var notes = await factory.AsOrgAsync((db, _) => db.Notifications.AsNoTracking().Where(n => n.UserId == managerId && n.Title == "Test page B").ToListAsync(Ct));
        var note = Assert.Single(notes);
        Assert.Equal(NotificationType.NeedsYou, note.Type);
        Assert.Contains("off until Mon 7 Dec, so it can't be done this week. Plan it for Mon 7 Dec 09:00?", note.Body);
        Assert.Single(_host.Push.To(endpoint), p => $"{p.Title} {p.Body}".Contains("Test page B", StringComparison.Ordinal));

        // The time off is cancelled: it fits again, and nothing waits for the manager.
        await factory.AsOrgAsync((db, _) => db.CalendarEvents.Where(e => e.UserId == noa.Id && e.Kind == CalendarEventKind.Leave).ExecuteDeleteAsync(Ct));
        await noa.Client.GetFromJsonAsync<JsonElement>("/api/week", Ct);
        Assert.StartsWith("03", Assert.Single(await BlocksAsync("Test page B")));
        Assert.Empty(await MissesAsync(manager, "Test page B"));
    }

    [Fact]
    public async Task A_full_week_says_no_room_and_another_date_or_person_can_be_chosen()
    {
        factory.Clock.Set(L(2, "09:00"));
        var manager = await factory.ManagerAsync();
        var full = await factory.MemberAsync("full.week@example.com");
        var other = await factory.MemberAsync("other.free@example.com");
        await factory.AsOrgAsync((db, org) =>
        {
            foreach (var day in new[] { 2, 3, 4, 8 })
            {
                db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = full.Id, Title = "Secret merger talks", Start = L(day, "07:00"), End = L(day, "21:00") });
            }

            return System.Threading.Tasks.Task.CompletedTask;
        });
        await using var mcp = await factory.McpAsync(await manager.TokenAsync());

        var (text, _) = await mcp.CallAsync("add_task", Task("full.week@example.com", "Test page C"));
        Assert.Contains("has no room for \"Test page C\" this week. Plan it for Monday 7 December", text);
        Assert.DoesNotContain("merger", text);

        // Tuesday the 8th is full as well: the same question again, about that day.
        var miss = Assert.Single(await MissesAsync(manager, "Test page C")).GetProperty("id").GetGuid();
        var picked = await manager.PostAsJsonAsync($"/api/attention/doesnt-fit/{miss}", new { answer = "pickDate", date = "2026-12-08" }, Ct);
        picked.EnsureSuccessStatusCode();
        var still = (await picked.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("stillDoesntFit");
        Assert.Equal("by", still.GetProperty("frame").GetString());
        Assert.Empty(await BlocksAsync("Test page C"));

        // Only whoever gave it answers.
        var next = still.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await full.Client.PostAsJsonAsync($"/api/attention/doesnt-fit/{next}", new { answer = "planThen" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.PostAsJsonAsync($"/api/attention/doesnt-fit/{next}", new { answer = "pickDate", date = "2026-12-01" }, Ct)).StatusCode);

        var (date, dateError) = await mcp.CallAsync("reply_to_task", new { task = "Test page C", reply = "pick_date", when = "2026-12-09" });
        Assert.False(dateError, date);
        Assert.StartsWith("09", Assert.Single(await BlocksAsync("Test page C")));

        var (second, _) = await mcp.CallAsync("add_task", Task("full.week@example.com", "Test page D"));
        Assert.Contains("no room", second);
        var (given, givenError) = await mcp.CallAsync("reply_to_task", new { task = "Test page D", reply = "give_to", person = "other.free@example.com" });
        Assert.False(givenError, given);
        Assert.Contains("other.free@example.com", given);
        Assert.Equal(other.Id, await factory.AsOrgAsync((db, _) => db.WorkItems.Where(i => i.Title == "Test page D").Select(i => i.OwnerId!.Value).SingleAsync(Ct)));
        Assert.StartsWith("02", Assert.Single(await BlocksAsync("Test page D")));
    }

    [Fact]
    public async Task This_week_with_a_later_deadline_is_missed_but_a_later_deadline_alone_is_not()
    {
        factory.Clock.Set(L(2, "09:00"));
        var manager = await factory.ManagerAsync();
        var ari = await factory.MemberAsync("ari.dates@example.com");
        await OffAsync(ari.Id, 2, 5);
        await using var mcp = await factory.McpAsync(await manager.TokenAsync());

        var (asked, _) = await mcp.CallAsync("add_task", Task("ari.dates@example.com", "Test page E", "this_week", "2026-12-18"));
        Assert.Contains("is off until Monday 7 December", asked);

        // Needed by the 18th, and next week has room: nothing to ask.
        await mcp.CallAsync("add_task", Task("ari.dates@example.com", "Test page F", null, "2026-12-18"));
        Assert.Empty(await MissesAsync(manager, "Test page F"));

        // Off for longer than its deadline: asked at once, not in two weeks.
        await OffAsync(ari.Id, 7, 19);
        await mcp.CallAsync("add_task", Task("ari.dates@example.com", "Test page G", null, "2026-12-18"));
        Assert.Equal("2026-12-21", Assert.Single(await MissesAsync(manager, "Test page G")).GetProperty("awayUntil").GetString());
    }

    [Fact]
    public async Task Unanswered_it_stays_unplaced_the_week_after()
    {
        factory.Clock.Set(L(2, "09:00"));
        var manager = await factory.ManagerAsync();
        var gil = await factory.MemberAsync("gil.waits@example.com");
        await OffAsync(gil.Id, 2, 5);
        await using var mcp = await factory.McpAsync(await manager.TokenAsync());
        await mcp.CallAsync("add_task", Task("gil.waits@example.com", "Test page H"));

        factory.Clock.Set(L(8, "09:00"));
        await gil.Client.GetFromJsonAsync<JsonElement>("/api/week", Ct);

        Assert.Empty(await BlocksAsync("Test page H"));
        // The date suggested has passed, so it is a new one.
        var miss = Assert.Single(await MissesAsync(manager, "Test page H"));
        Assert.True(miss.GetProperty("suggested").GetProperty("start").GetDateTimeOffset() >= L(8, "09:00"));
    }

    [Fact]
    public async Task Work_you_give_yourself_is_planned_as_before()
    {
        factory.Clock.Set(L(2, "09:00"));
        var own = await factory.MemberAsync("own.work@example.com");
        await OffAsync(own.Id, 2, 5);
        await own.Client.CreateTaskAsync(new { title = "Test page I", effortSeconds = 1200, horizon = "thisWeek" });

        await own.Client.GetFromJsonAsync<JsonElement>("/api/week?start=2026-12-07", Ct);

        Assert.NotEmpty(await BlocksAsync("Test page I"));
        Assert.Empty(await MissesAsync(own.Client, "Test page I"));
    }
}
