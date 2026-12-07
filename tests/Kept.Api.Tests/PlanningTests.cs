using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Planning;
using Kept.Core.Calendar;
using Kept.Core.People;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>The planning API end to end: day, week, replan and fit, with blocks and PlanEvents saved.</summary>
public sealed class PlanningTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026; Malta is UTC+1 in winter.
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm, int day = 0) =>
        new DateTimeOffset(2026, 12, 3 + day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm));

    private async Task<(HttpClient Client, Guid Id)> MayaAsync(string email)
    {
        factory.Clock.Set(NineLocal);
        var maya = await factory.MemberAsync(email);
        await factory.AsOrgAsync((db, org) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Client call · Halden & Co", Start = Local("13:00").ToUniversalTime(), End = Local("14:00").ToUniversalTime(), Audience = MeetingAudience.Client, Lateness = Lateness.BeOnTime });
            db.Constants.Add(new Constant { OrgId = org, OwnerId = maya.Id, Name = "Lunch", Days = [DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(12, 0), WindowEnd = new(14, 0) });
            return Task.CompletedTask;
        });
        await Create(maya.Client, new { title = "Research pricing options", effortSeconds = 7200, splittable = true, minBlockMinutes = 60, rank = 70, tags = new[] { "#pricing" } });
        return maya;
    }

    private static async Task<JsonElement> Create(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<JsonElement> Day(HttpClient client) => await client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);

    [Fact]
    public async Task The_day_is_a_calendar_with_blocks_shoulders_constants_and_a_summary()
    {
        var maya = await MayaAsync("maya.day@example.com");

        var day = await Day(maya.Client);

        Assert.Equal("2026-12-03", day.GetProperty("date").GetString());
        var call = Assert.Single(day.GetProperty("events").EnumerateArray());
        Assert.Equal(("client", "beOnTime"), (call.GetProperty("audience").GetString(), call.GetProperty("lateness").GetString()));

        var research = Assert.Single(day.GetProperty("blocks").EnumerateArray());
        Assert.Equal("focus", research.GetProperty("blockType").GetString());
        Assert.Equal(Local("09:00"), research.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(Local("11:00"), research.GetProperty("end").GetDateTimeOffset());
        Assert.Equal(["#pricing"], research.GetProperty("task").GetProperty("tags").EnumerateArray().Select(t => t.GetString()));

        var lunch = Assert.Single(day.GetProperty("constants").EnumerateArray());
        Assert.Equal("Lunch", lunch.GetProperty("name").GetString());
        Assert.Equal(Local("12:00"), lunch.GetProperty("start").GetDateTimeOffset());

        Assert.Equal(["prep", "wrapUp"], day.GetProperty("shoulders").EnumerateArray().Select(s => s.GetProperty("kind").GetString()));
        var summary = day.GetProperty("summary");
        Assert.Equal(60 + 120, summary.GetProperty("plannedMinutes").GetInt32());
        Assert.Equal(60 + 120 + 15 + 10, summary.GetProperty("actualMinutes").GetInt32());
        Assert.Equal(45, summary.GetProperty("constantMinutes").GetInt32());
        Assert.Equal("block", day.GetProperty("now").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task The_plan_is_saved_and_stays_put_when_nothing_changed()
    {
        var maya = await MayaAsync("maya.stable@example.com");

        await Day(maya.Client);
        factory.Clock.Set(NineLocal.AddMinutes(20));
        var again = await Day(maya.Client);

        Assert.Empty(again.GetProperty("report").GetProperty("moves").EnumerateArray());
        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal(1, await db.ScheduledBlocks.CountAsync(b => b.UserId == maya.Id, Ct));
            var events = await db.PlanEvents.Where(e => e.UserId == maya.Id).Select(e => e.Kind).ToListAsync(Ct);
            Assert.Equal([PlanEventKind.Scheduled], events);
        });
    }

    [Fact]
    public async Task An_interrupt_places_the_reply_and_logs_what_it_pushed()
    {
        var maya = await MayaAsync("maya.interrupt@example.com");
        await Day(maya.Client);

        factory.Clock.Set(NineLocal.AddMinutes(40));
        var reply = await Create(maya.Client, new { title = "Reply to Lina · Brightpath", effortSeconds = 1200, minBlockMinutes = 20, targetAt = Local("10:30"), deadlineAt = Local("14:00") });
        var response = await maya.Client.PostAsJsonAsync("/api/plan/replan", new { date = "2026-12-03", interrupt = true }, Ct);
        response.EnsureSuccessStatusCode();
        var day = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        var replyBlock = day.GetProperty("blocks").EnumerateArray().Single(b => b.GetProperty("blockType").GetString() == "deadline");
        Assert.Equal(Local("09:55"), replyBlock.GetProperty("start").GetDateTimeOffset());
        var move = day.GetProperty("report").GetProperty("moves").EnumerateArray().Single(m => m.GetProperty("kind").GetString() != "added");
        Assert.Equal(("Research pricing options", "deadlineWork", "Reply to Lina · Brightpath"),
            (move.GetProperty("title").GetString(), move.GetProperty("cause").GetString(), move.GetProperty("causeTitle").GetString()));

        await factory.AsOrgAsync(async (db, _) =>
        {
            var logged = await db.PlanEvents.SingleAsync(e => e.UserId == maya.Id && e.Kind != PlanEventKind.Scheduled, Ct);
            Assert.Equal(reply.GetProperty("id").GetGuid(), logged.CauseWorkItemId);
            Assert.Contains("Reply to Lina", logged.Reason);
            Assert.NotNull(logged.Before);
        });
    }

    [Fact]
    public async Task The_week_has_seven_days_from_monday()
    {
        var maya = await MayaAsync("maya.week@example.com");

        var week = await maya.Client.GetFromJsonAsync<JsonElement>("/api/week?start=2026-12-03", Ct);

        Assert.Equal("2026-11-30", week.GetProperty("start").GetString());
        var days = week.GetProperty("days").EnumerateArray().ToList();
        Assert.Equal(7, days.Count);
        Assert.Equal(480, days[0].GetProperty("summary").GetProperty("workingMinutes").GetInt32());
        Assert.Equal(0, days[5].GetProperty("summary").GetProperty("workingMinutes").GetInt32());
        Assert.Single(days[3].GetProperty("blocks").EnumerateArray());
    }

    [Fact]
    public async Task Fit_answers_what_would_move_and_saves_nothing()
    {
        var maya = await MayaAsync("maya.fit@example.com");
        await Day(maya.Client);

        var response = await maya.Client.PostAsJsonAsync("/api/plan/fit", new { title = "Partner report", effortSeconds = 3600, rank = 90, horizon = "today", date = "2026-12-03" }, Ct);
        var fit = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.True(fit.GetProperty("fits").GetBoolean());
        Assert.Equal(Local("09:00"), fit.GetProperty("placement")[0].GetProperty("start").GetDateTimeOffset());
        var move = Assert.Single(fit.GetProperty("moves").EnumerateArray());
        Assert.Equal("Research pricing options", move.GetProperty("title").GetString());
        await factory.AsOrgAsync(async (db, _) => Assert.Equal(1, await db.ScheduledBlocks.CountAsync(b => b.UserId == maya.Id, Ct)));
    }

    [Fact]
    public async Task Only_managers_check_fit_for_someone_else_and_they_see_only_their_own_tasks_by_name()
    {
        var maya = await MayaAsync("maya.fitother@example.com");
        var noa = await factory.MemberAsync("noa.fitother@example.com");
        var dana = await factory.ManagerAsync();
        var body = new { userId = maya.Id, title = "Partner report", effortSeconds = 3600, rank = 90, horizon = "today", date = "2026-12-03" };

        Assert.Equal(HttpStatusCode.Forbidden, (await noa.Client.PostAsJsonAsync("/api/plan/fit", body, Ct)).StatusCode);
        var fit = await (await dana.PostAsJsonAsync("/api/plan/fit", body, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var move = Assert.Single(fit.GetProperty("moves").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, move.GetProperty("title").ValueKind);
    }

    [Fact]
    public async Task Planning_needs_a_signed_in_person()
    {
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/day", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/plan/replan", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_attention_badge_counts_unassigned_missions_and_work_to_accept()
    {
        var omer = await factory.MemberAsync("omer.badge@example.com");
        var dana = await factory.ManagerAsync();
        await Create(dana, new { title = "From Dana for Omer", ownerId = omer.Id });

        var count = await omer.Client.GetFromJsonAsync<JsonElement>("/api/attention/count", Ct);

        Assert.Equal(1, count.GetProperty("toAccept").GetInt32());
        Assert.Equal(count.GetProperty("toAccept").GetInt32() + count.GetProperty("unassigned").GetInt32() + count.GetProperty("missed").GetInt32(),
            count.GetProperty("total").GetInt32());
    }

    /// <summary>A task of Maya's, a block of it placed by hand at <paramref name="blockStart"/>, and optionally a clock started at <paramref name="runningSince"/>.</summary>
    private async Task<Guid> TaskWithBlockAsync(Guid owner, string title, int minutes, DateTimeOffset blockStart, DateTimeOffset? runningSince = null)
    {
        var id = Guid.Empty;
        blockStart = blockStart.ToUniversalTime();
        runningSince = runningSince?.ToUniversalTime();
        await factory.AsOrgAsync((db, org) =>
        {
            var item = new WorkItem { OrgId = org, Title = title, OwnerId = owner, CreatedById = owner, Status = WorkStatus.Open, EffortSeconds = minutes * 60, Rank = 10,
                CreatedAt = blockStart.AddDays(-1), UpdatedAt = blockStart.AddDays(-1) };
            db.WorkItems.Add(item);
            db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = org, UserId = owner, WorkItemId = item.Id, Start = blockStart, End = blockStart.AddMinutes(minutes), PlannedAt = blockStart.AddDays(-1) });
            if (runningSince is { } since)
            {
                db.TimeEntries.Add(new TimeEntry { OrgId = org, UserId = owner, WorkItemId = item.Id, Start = since, Source = TimeEntrySource.Prompt });
            }

            id = item.Id;
            return Task.CompletedTask;
        });
        return id;
    }

    private async Task<List<JsonElement>> ReplanAsync(HttpClient client, Guid task)
    {
        var response = await client.PostAsJsonAsync("/api/plan/replan", new { date = "2026-12-03" }, Ct);
        response.EnsureSuccessStatusCode();
        var day = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return [.. day.GetProperty("blocks").EnumerateArray().Where(b => b.TryGetProperty("task", out var t) && t.ValueKind == JsonValueKind.Object && t.GetProperty("id").GetGuid() == task)];
    }

    private static int Minutes(IEnumerable<JsonElement> blocks) =>
        blocks.Sum(b => (int)(b.GetProperty("end").GetDateTimeOffset() - b.GetProperty("start").GetDateTimeOffset()).TotalMinutes);

    [Fact]
    public async Task A_block_missed_yesterday_is_planned_again_today_in_full()
    {
        var maya = await MayaAsync("maya.missed@example.com");
        var reply = await TaskWithBlockAsync(maya.Id, "Reply on deal terms", 30, Local("10:00", day: -1));

        var today = await ReplanAsync(maya.Client, reply);

        Assert.Equal(30, Minutes(today));
        Assert.All(today, b => Assert.True(b.GetProperty("start").GetDateTimeOffset() >= Local("09:00")));
    }

    [Fact]
    public async Task A_task_still_running_past_its_estimate_stays_on_today_from_now()
    {
        var maya = await MayaAsync("maya.running@example.com");
        // Planned yesterday 11:00–11:20, started then and never stopped.
        var reply = await TaskWithBlockAsync(maya.Id, "Reply on deal terms", 20, Local("11:00", day: -1), runningSince: Local("11:00", day: -1));

        var today = await ReplanAsync(maya.Client, reply);

        var block = Assert.Single(today);
        Assert.Equal((Local("09:00"), Local("09:15")), (block.GetProperty("start").GetDateTimeOffset(), block.GetProperty("end").GetDateTimeOffset()));
    }

    [Fact]
    public async Task A_block_that_passed_earlier_today_still_counts_but_the_task_keeps_a_short_block()
    {
        var maya = await MayaAsync("maya.passed@example.com");
        var reply = await TaskWithBlockAsync(maya.Id, "Reply on deal terms", 30, Local("09:00"));
        factory.Clock.Set(Local("10:00").ToUniversalTime());

        var later = (await ReplanAsync(maya.Client, reply)).Where(b => b.GetProperty("start").GetDateTimeOffset() >= Local("10:00")).ToList();

        // Its 30 minutes passed today, so they count as used; it's still open, so it keeps 15 more.
        Assert.Equal(PlanningService.OverrunMinutes, Minutes(later));
    }
}
