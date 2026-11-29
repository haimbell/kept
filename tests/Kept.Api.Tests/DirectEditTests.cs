using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Calendar;
using Kept.Core.People;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>Changing the plan by hand: dragging and resizing blocks, moving a constant for a day or every day, and what "Replan week" says.</summary>
public sealed class DirectEditTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026, 09:00 in Malta (UTC+1).
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm, int day = 0) =>
        new DateTimeOffset(2026, 12, 3 + day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm));

    private async Task<(HttpClient Client, Guid Id)> MayaAsync(string email, bool tasks = true)
    {
        factory.Clock.Set(NineLocal);
        var maya = await factory.MemberAsync(email);
        await factory.AsOrgAsync((db, org) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Client call", Start = Local("13:00").ToUniversalTime(), End = Local("14:00").ToUniversalTime(), Audience = MeetingAudience.Client });
            db.Constants.Add(new Constant { OrgId = org, OwnerId = maya.Id, Name = "Lunch", Days = [DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(12, 0), WindowEnd = new(14, 0) });
            return Task.CompletedTask;
        });
        if (tasks)
        {
            await Create(maya.Client, new { title = "Research pricing options", effortSeconds = 7200, minBlockMinutes = 60, rank = 70 });
            await Create(maya.Client, new { title = "Write the report", effortSeconds = 3600, rank = 50 });
        }

        return maya;
    }

    private static async Task Create(HttpClient client, object body) =>
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/tasks", body, Ct)).StatusCode);

    private static async Task<JsonElement> Day(HttpClient client, string date = "2026-12-03") =>
        await client.GetFromJsonAsync<JsonElement>($"/api/day?date={date}", Ct);

    private static JsonElement BlockOf(JsonElement day, string title) =>
        day.GetProperty("blocks").EnumerateArray().Single(b => b.GetProperty("task").GetProperty("title").GetString() == title);

    private static (DateTimeOffset, DateTimeOffset) At(JsonElement e) => (e.GetProperty("start").GetDateTimeOffset(), e.GetProperty("end").GetDateTimeOffset());

    private static Task<HttpResponseMessage> Edit(HttpClient client, JsonElement block, DateTimeOffset start, DateTimeOffset end, bool pinned = true) =>
        client.PutAsJsonAsync($"/api/plan/blocks/{block.GetProperty("id").GetGuid()}", new { start, end, pinned }, Ct);

    [Fact]
    public async Task A_dragged_block_is_pinned_where_it_was_dropped_and_replan_week_flows_the_rest_around_it()
    {
        var maya = await MayaAsync("maya.drag@example.com");
        var day = await Day(maya.Client);
        Assert.Equal((Local("09:00"), Local("11:00")), At(BlockOf(day, "Research pricing options")));
        Assert.Equal((Local("11:00"), Local("12:00")), At(BlockOf(day, "Write the report")));

        var response = await Edit(maya.Client, BlockOf(day, "Research pricing options"), Local("15:00"), Local("17:00"));
        response.EnsureSuccessStatusCode();

        day = await Day(maya.Client);
        var research = BlockOf(day, "Research pricing options");
        Assert.Equal((Local("15:00"), Local("17:00")), At(research));
        Assert.True(research.GetProperty("pinned").GetBoolean());
        // Stable: the report stays where it was until the person asks for a replan.
        Assert.Equal((Local("11:00"), Local("12:00")), At(BlockOf(day, "Write the report")));

        var replan = await (await maya.Client.PostAsJsonAsync("/api/plan/replan", new { date = "2026-12-03" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((Local("09:00"), Local("10:00")), At(BlockOf(replan, "Write the report")));
        Assert.Equal((Local("15:00"), Local("17:00")), At(BlockOf(replan, "Research pricing options")));
        var summary = replan.GetProperty("replan");
        Assert.Equal((2, 1, 0, 0, 1), (summary.GetProperty("openTasks").GetInt32(), summary.GetProperty("moved").GetInt32(),
            summary.GetProperty("placed").GetInt32(), summary.GetProperty("didNotFit").GetInt32(), summary.GetProperty("pinned").GetInt32()));
    }

    [Fact]
    public async Task Resizing_a_tasks_only_block_sets_its_estimate_and_undo_puts_everything_back()
    {
        var maya = await MayaAsync("maya.resize@example.com");
        var research = BlockOf(await Day(maya.Client), "Research pricing options");

        var resized = await (await Edit(maya.Client, research, Local("09:00"), Local("10:30"))).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(5400, resized.GetProperty("effortSeconds").GetInt32());
        var day = await Day(maya.Client);
        Assert.Equal((Local("09:00"), Local("10:30")), At(BlockOf(day, "Research pricing options")));
        Assert.Equal(5400, BlockOf(day, "Research pricing options").GetProperty("task").GetProperty("effortSeconds").GetInt32());

        // Undo: the old start and end, not pinned. The estimate goes back with the length.
        (await Edit(maya.Client, BlockOf(day, "Research pricing options"), Local("09:00"), Local("11:00"), pinned: false)).EnsureSuccessStatusCode();
        day = await Day(maya.Client);
        var back = BlockOf(day, "Research pricing options");
        Assert.Equal((Local("09:00"), Local("11:00")), At(back));
        Assert.False(back.GetProperty("pinned").GetBoolean());
        Assert.Equal(7200, back.GetProperty("task").GetProperty("effortSeconds").GetInt32());
    }

    [Fact]
    public async Task Blocks_cannot_go_into_the_past_and_only_their_owner_can_move_them()
    {
        var maya = await MayaAsync("maya.dragrules@example.com");
        var noa = await factory.MemberAsync("noa.dragrules@example.com");
        var research = BlockOf(await Day(maya.Client), "Research pricing options");

        Assert.Equal(HttpStatusCode.BadRequest, (await Edit(maya.Client, research, Local("07:00"), Local("09:00"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Edit(noa.Client, research, Local("15:00"), Local("17:00"))).StatusCode);
    }

    [Fact]
    public async Task A_constant_moved_on_one_day_moves_only_that_day_and_every_day_edits_the_constant()
    {
        var maya = await MayaAsync("maya.lunchday@example.com", tasks: false);
        var id = (await maya.Client.GetFromJsonAsync<JsonElement>("/api/constants", Ct)).GetProperty("mine")[0].GetProperty("id").GetGuid();

        var moved = await maya.Client.PutAsJsonAsync($"/api/constants/{id}/days/2026-12-03", new { start = "11:00:00", durationMinutes = 60 }, Ct);
        moved.EnsureSuccessStatusCode();

        var lunch = (await Day(maya.Client)).GetProperty("constants")[0];
        Assert.Equal((Local("11:00"), Local("12:00")), At(lunch));
        Assert.True(lunch.GetProperty("moved").GetBoolean());
        var nextWeek = (await Day(maya.Client, "2026-12-10")).GetProperty("constants")[0];
        Assert.Equal((Local("12:00", 7), Local("12:45", 7)), At(nextWeek));
        Assert.False(nextWeek.GetProperty("moved").GetBoolean());

        // Not a day it is kept on.
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PutAsJsonAsync($"/api/constants/{id}/days/2026-12-04", new { start = "11:00:00", durationMinutes = 60 }, Ct)).StatusCode);

        // "Every day instead": the day's move goes and the constant itself gets the new time.
        (await maya.Client.DeleteAsync($"/api/constants/{id}/days/2026-12-03", Ct)).EnsureSuccessStatusCode();
        (await maya.Client.PutAsJsonAsync($"/api/constants/{id}", new { name = "Lunch", days = new[] { "thursday" }, durationMinutes = 60, windowStart = "11:00:00", windowEnd = "12:00:00", managerSees = "unnamed" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((Local("11:00", 7), Local("12:00", 7)), At((await Day(maya.Client, "2026-12-10")).GetProperty("constants")[0]));
        Assert.False((await Day(maya.Client)).GetProperty("constants")[0].GetProperty("moved").GetBoolean());
    }

    [Fact]
    public async Task Moves_for_past_days_are_pruned_on_the_next_change()
    {
        var maya = await MayaAsync("maya.lunchprune@example.com", tasks: false);
        var id = (await maya.Client.GetFromJsonAsync<JsonElement>("/api/constants", Ct)).GetProperty("mine")[0].GetProperty("id").GetGuid();
        await maya.Client.PutAsJsonAsync($"/api/constants/{id}/days/2026-12-03", new { start = "11:00:00", durationMinutes = 45 }, Ct);
        await maya.Client.PutAsJsonAsync($"/api/constants/{id}/days/2026-12-10", new { start = "11:00:00", durationMinutes = 45 }, Ct);

        factory.Clock.Set(NineLocal.AddDays(1));
        var after = await (await maya.Client.PutAsJsonAsync($"/api/constants/{id}/days/2026-12-10", new { start = "11:30:00", durationMinutes = 45 }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var day = Assert.Single(after.GetProperty("moved").EnumerateArray());
        Assert.Equal("2026-12-10", day.GetProperty("date").GetString());
        await factory.AsOrgAsync(async (db, _) =>
        {
            var stored = await db.Constants.SingleAsync(c => c.Id == id, Ct);
            Assert.Equal([new DateOnly(2026, 12, 10)], stored.Overrides.Select(o => o.Date));
        });
    }

    [Fact]
    public async Task Replan_week_with_nothing_to_place_says_so()
    {
        var maya = await MayaAsync("maya.replanempty@example.com", tasks: false);

        var replan = await (await maya.Client.PostAsJsonAsync("/api/plan/replan", new { }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var summary = replan.GetProperty("replan");
        Assert.Equal((0, 0, 0), (summary.GetProperty("openTasks").GetInt32(), summary.GetProperty("moved").GetInt32(), summary.GetProperty("placed").GetInt32()));
    }
    [Fact]
    public async Task A_block_dropped_on_a_meeting_or_another_pinned_block_stays_there_and_says_what_it_overlaps()
    {
        var maya = await MayaAsync("maya.overlap@example.com");
        var day = await Day(maya.Client);

        var onCall = await (await Edit(maya.Client, BlockOf(day, "Write the report"), Local("13:30"), Local("14:30"))).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var overlap = Assert.Single(onCall.GetProperty("overlaps").EnumerateArray());
        Assert.Equal(("meeting", "Client call"), (overlap.GetProperty("kind").GetString(), overlap.GetProperty("title").GetString()));

        day = await Day(maya.Client);
        var report = BlockOf(day, "Write the report");
        Assert.Equal((Local("13:30"), Local("14:30")), At(report));
        Assert.Equal("Client call", Assert.Single(report.GetProperty("overlaps").EnumerateArray()).GetProperty("title").GetString());
        Assert.Empty(BlockOf(day, "Research pricing options").GetProperty("overlaps").EnumerateArray());

        // Onto the pinned report, clear of the call: it names the report; the report now names both.
        var onBlock = await (await Edit(maya.Client, BlockOf(day, "Research pricing options"), Local("14:00"), Local("16:00"))).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var hit = Assert.Single(onBlock.GetProperty("overlaps").EnumerateArray());
        Assert.Equal(("block", "Write the report"), (hit.GetProperty("kind").GetString(), hit.GetProperty("title").GetString()));
        Assert.Equal(2, BlockOf(await Day(maya.Client), "Write the report").GetProperty("overlaps").GetArrayLength());

        // Moved clear of everything: nothing to say.
        var clear = await (await Edit(maya.Client, BlockOf(await Day(maya.Client), "Write the report"), Local("16:00"), Local("17:00"))).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Empty(clear.GetProperty("overlaps").EnumerateArray());
    }

    [Fact]
    public async Task A_new_task_pinned_to_a_time_stays_at_its_start_and_the_rest_plans_around_it()
    {
        var maya = await MayaAsync("maya.addpin@example.com");

        var created = await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Call the bank", effortSeconds = 3600, pinAt = Local("09:30") }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var day = await Day(maya.Client);
        var bank = BlockOf(day, "Call the bank");
        Assert.Equal((Local("09:30"), Local("10:30")), At(bank));
        Assert.True(bank.GetProperty("pinned").GetBoolean());
        Assert.Single(day.GetProperty("blocks").EnumerateArray(), b => b.GetProperty("task").GetProperty("title").GetString() == "Call the bank");

        // "Replan week" places everything else afresh, around it.
        var replan = await (await maya.Client.PostAsJsonAsync("/api/plan/replan", new { date = "2026-12-03" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((Local("09:30"), Local("10:30")), At(BlockOf(replan, "Call the bank")));
        foreach (var b in replan.GetProperty("blocks").EnumerateArray().Where(b => b.GetProperty("task").GetProperty("title").GetString() != "Call the bank"))
        {
            var (start, end) = At(b);
            Assert.True(end <= Local("09:30") || start >= Local("10:30"), $"{b.GetProperty("task").GetProperty("title")} sits on the pinned call");
        }
    }

    [Fact]
    public async Task Pinning_a_new_task_onto_a_meeting_asks_first_and_pin_anyway_keeps_it_there()
    {
        var maya = await MayaAsync("maya.addpinclash@example.com", tasks: false);

        var clash = await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Draft the memo", effortSeconds = 5400, pinAt = Local("12:00") }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        var overlap = Assert.Single((await clash.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("overlaps").EnumerateArray());
        Assert.Equal(("meeting", "Client call"), (overlap.GetProperty("kind").GetString(), overlap.GetProperty("title").GetString()));
        Assert.Empty(await maya.Client.GetFromJsonAsync<JsonElement[]>("/api/tasks", Ct) ?? []);

        var anyway = await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Draft the memo", effortSeconds = 5400, pinAt = Local("12:00"), pinAnyway = true }, Ct);
        Assert.Equal(HttpStatusCode.Created, anyway.StatusCode);
        var memo = BlockOf(await Day(maya.Client), "Draft the memo");
        Assert.Equal((Local("12:00"), Local("13:30")), At(memo));
        Assert.Equal("Client call", Assert.Single(memo.GetProperty("overlaps").EnumerateArray()).GetProperty("title").GetString());

        // Not in the past, and not on someone else's week.
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Late", effortSeconds = 1800, pinAt = Local("07:00") }, Ct)).StatusCode);
    }
}
