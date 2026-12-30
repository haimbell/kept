using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Calendar;
using Kept.Core.People;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>Undo (#201): a change to the plan is put back with everything it pushed aside, except what the person has touched since.</summary>
public sealed class UndoTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026, 09:00 in Malta (UTC+1).
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm, int day = 0) =>
        new DateTimeOffset(2026, 12, 3 + day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm));

    /// <summary>Research 09:00–10:00, then the report 10:00–10:30, then recurring support 10:30–11:30.</summary>
    private async Task<(HttpClient Client, Guid Id)> MayaAsync(string email)
    {
        factory.Clock.Set(NineLocal);
        var maya = await factory.MemberAsync(email);
        await maya.Client.CreateTaskAsync(new { title = "Research pricing", effortSeconds = 3600, minBlockMinutes = 60, horizon = "today", rank = 70 });
        await maya.Client.CreateTaskAsync(new { title = "Write the report", effortSeconds = 1800, minBlockMinutes = 30, horizon = "today", rank = 50 });
        await factory.AsOrgAsync((db, org) =>
        {
            db.RecurringWork.Add(new RecurringWork { OrgId = org, OwnerId = maya.Id, Title = "Support rota", MinMinutes = 60, TargetMinutes = 60, MaxMinutes = 60, MinBlockMinutes = 60, Horizon = Horizon.Today, Rank = 30 });
            return Task.CompletedTask;
        });
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
        return maya;
    }

    private const string Usual = "Research pricing 03 09:00–10:00 | Write the report 03 10:00–10:30 | Support rota 03 10:30–11:30";

    /// <summary>The person's saved blocks in order, in Malta time ("Research pricing 03 09:00–10:00 | …"; * is pinned).</summary>
    private Task<string> PlanAsync(Guid user) => factory.AsOrgAsync(async (db, _) =>
    {
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.UserId == user).OrderBy(b => b.Start).ToListAsync(Ct);
        var tasks = await db.WorkItems.AsNoTracking().Where(t => t.OwnerId == user).ToDictionaryAsync(t => t.Id, t => t.Title, Ct);
        var recurring = await db.RecurringWork.AsNoTracking().Where(r => r.OwnerId == user).ToDictionaryAsync(r => r.Id, r => r.Title, Ct);
        string At(DateTimeOffset x, string format) => x.ToOffset(TimeSpan.FromHours(1)).ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        return string.Join(" | ", blocks.Select(b => $"{(b.WorkItemId is { } t ? tasks[t] : recurring[b.RecurringWorkId!.Value])} {At(b.Start, "dd HH:mm")}–{At(b.End, "HH:mm")}{(b.Pinned ? "*" : "")}"));
    });

    private static readonly object Urgent = new { title = "Test the signup page", why = "Check it on a phone; done when both forms work.", effort_minutes = 60, horizon = "today", rank = 95 };

    private Task<Guid> BlockIdAsync(Guid user, string title) => factory.AsOrgAsync((db, _) =>
        db.ScheduledBlocks.Where(b => b.UserId == user && db.WorkItems.Any(t => t.Id == b.WorkItemId && t.Title == title)).Select(b => b.Id).SingleAsync(Ct));

    private static async Task<JsonElement> UndoAsync(HttpClient client, JsonElement undo, bool onlyPushed = false)
    {
        var response = await client.PostAsJsonAsync($"/api/plan/changes/{undo.GetProperty("id").GetGuid()}/undo", new { onlyPushed }, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    [Fact]
    public async Task Undoing_an_added_task_puts_back_everything_it_pushed_recurring_work_too()
    {
        var maya = await MayaAsync("maya.undoadd@example.com");
        await using var mcp = await factory.McpAsync(await maya.Client.TokenAsync());

        var (added, error) = await mcp.CallAsync("add_task", Urgent);
        Assert.False(error, added);
        Assert.Contains("undo", added, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("Test the signup page 03 09:00–10:00 | Research pricing 03 10:00–11:00", await PlanAsync(maya.Id));

        // Noticed a few minutes later: the slots at 09:00 have just begun, and still go back whole.
        factory.Clock.Set(NineLocal.AddMinutes(4));

        var (undone, undoError) = await mcp.CallAsync("undo");
        Assert.False(undoError, undone);
        Assert.Contains("Test the signup page", undone);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
        Assert.Equal(WorkStatus.Dropped, await factory.AsOrgAsync((db, _) => db.WorkItems.Where(t => t.OwnerId == maya.Id && t.Title == "Test the signup page").Select(t => t.Status).SingleAsync(Ct)));

        // It stays that way on the next replan, and there is nothing more to undo.
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
        var (nothing, nothingError) = await mcp.CallAsync("undo");
        Assert.True(nothingError, nothing);
    }

    [Fact]
    public async Task After_the_task_moves_away_what_it_pushed_can_go_back_without_it()
    {
        var maya = await MayaAsync("maya.undopushed@example.com");
        await using var mcp = await factory.McpAsync(await maya.Client.TokenAsync());
        await mcp.CallAsync("add_task", Urgent);

        var (moved, error) = await mcp.CallAsync("reschedule", new { task = "signup page", to = "2026-12-07" });
        Assert.False(error, moved);
        Assert.Contains("pushed_work", moved);
        // Stability: nothing goes back on its own.
        Assert.Contains("Research pricing 03 10:00–11:00", await PlanAsync(maya.Id));

        var (undone, undoError) = await mcp.CallAsync("undo", new { task = "signup page", what = "pushed_work" });
        Assert.False(undoError, undone);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
        var task = await factory.AsOrgAsync((db, _) => db.WorkItems.AsNoTracking().SingleAsync(t => t.OwnerId == maya.Id && t.Title == "Test the signup page", Ct));
        Assert.Equal((WorkStatus.Open, Local("00:00", 4)), (task.Status, task.NotBefore));
    }

    [Fact]
    public async Task Undo_twice_takes_back_the_move_and_then_the_add()
    {
        var maya = await MayaAsync("maya.undotwice@example.com");
        await using var mcp = await factory.McpAsync(await maya.Client.TokenAsync());
        await mcp.CallAsync("add_task", Urgent);
        var afterAdd = await PlanAsync(maya.Id);
        await mcp.CallAsync("reschedule", new { task = "signup page", to = "2026-12-07" });

        var (first, firstError) = await mcp.CallAsync("undo");
        Assert.False(firstError, first);
        Assert.Equal(afterAdd, await PlanAsync(maya.Id));
        var (second, secondError) = await mcp.CallAsync("undo");
        Assert.False(secondError, second);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
    }

    [Fact]
    public async Task Work_moved_by_hand_since_stays_and_a_taken_slot_is_named()
    {
        var maya = await MayaAsync("maya.undohand@example.com");
        await using var mcp = await factory.McpAsync(await maya.Client.TokenAsync());
        await mcp.CallAsync("add_task", Urgent);

        // The report goes to the afternoon by hand; a meeting lands on the research's old slot.
        (await maya.Client.PutAsJsonAsync($"/api/plan/blocks/{await BlockIdAsync(maya.Id, "Write the report")}", new { start = Local("15:00"), end = Local("15:30"), pinned = true }, Ct)).EnsureSuccessStatusCode();
        await factory.AsOrgAsync((db, org) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Standup", Start = Local("09:15").ToUniversalTime(), End = Local("09:30").ToUniversalTime() });
            return Task.CompletedTask;
        });

        var (undone, error) = await mcp.CallAsync("undo", new { task = "signup page" });
        Assert.False(error, undone);
        Assert.Contains("\"Research pricing\" couldn't go back", undone);
        Assert.Contains("\"Write the report\" stays", undone);
        var plan = await PlanAsync(maya.Id);
        Assert.Contains("Write the report 03 15:00–15:30*", plan);
        Assert.DoesNotContain("Research pricing 03 09:00", plan);
        Assert.DoesNotContain("signup", plan);
    }

    [Fact]
    public async Task An_old_time_that_has_passed_is_named()
    {
        var maya = await MayaAsync("maya.undolate@example.com");
        await using var mcp = await factory.McpAsync(await maya.Client.TokenAsync());
        await mcp.CallAsync("add_task", Urgent);
        factory.Clock.Set(NineLocal.AddMinutes(40));

        var (undone, error) = await mcp.CallAsync("undo");
        Assert.False(error, undone);
        Assert.Contains("\"Research pricing\" couldn't go back: its old time has passed", undone);
    }

    [Fact]
    public async Task Work_started_since_stays()
    {
        var maya = await MayaAsync("maya.undostarted@example.com");
        await using var mcp = await factory.McpAsync(await maya.Client.TokenAsync());
        await mcp.CallAsync("add_task", Urgent);
        var report = await factory.AsOrgAsync((db, _) => db.WorkItems.Where(t => t.OwnerId == maya.Id && t.Title == "Write the report").Select(t => t.Id).SingleAsync(Ct));
        (await maya.Client.PostAsync($"/api/tasks/{report}/start", null, Ct)).EnsureSuccessStatusCode();

        var (undone, error) = await mcp.CallAsync("undo");
        Assert.False(error, undone);
        Assert.Contains("\"Write the report\" stays", undone);
    }

    [Fact]
    public async Task A_manager_can_undo_what_they_added_without_seeing_titles_and_the_person_cannot_drop_it_that_way()
    {
        var maya = await MayaAsync("maya.undomanager@example.com");
        var noa = await factory.MemberAsync("noa.undomanager@example.com");
        var dana = await factory.ManagerAsync();
        await using var danas = await factory.McpAsync(await dana.TokenAsync());
        await using var mayas = await factory.McpAsync(await maya.Client.TokenAsync());

        var (added, error) = await danas.CallAsync("add_task", new { title = "Test the signup page", why = "Check it on a phone.", effort_minutes = 60, horizon = "today", rank = 95, person = "maya.undomanager@example.com" });
        Assert.False(error, added);
        var change = await factory.AsOrgAsync((db, _) => db.PlanChanges.Where(c => c.UserId == maya.Id).Select(c => c.Id).SingleAsync(Ct));

        // Hers to answer, not to make disappear; and nobody else's business.
        var (refused, refusedError) = await mayas.CallAsync("undo", new { task = "signup page" });
        Assert.True(refusedError);
        Assert.Contains("reply", refused);
        Assert.Equal(HttpStatusCode.NotFound, (await noa.Client.PostAsJsonAsync($"/api/plan/changes/{change}/undo", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await maya.Client.PostAsJsonAsync($"/api/plan/changes/{change}/undo", new { }, Ct)).StatusCode);

        var (undone, undoError) = await danas.CallAsync("undo");
        Assert.False(undoError, undone);
        Assert.DoesNotContain("Research", undone);
        Assert.DoesNotContain("report", undone);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
    }

    [Fact]
    public async Task Undoing_a_drag_puts_back_the_block_and_what_it_displaced()
    {
        var maya = await MayaAsync("maya.undodrag@example.com");
        var edited = await (await maya.Client.PutAsJsonAsync($"/api/plan/blocks/{await BlockIdAsync(maya.Id, "Write the report")}",
            new { start = Local("09:00"), end = Local("09:45"), pinned = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.NotEqual(Usual, await PlanAsync(maya.Id));

        var result = await UndoAsync(maya.Client, edited.GetProperty("undo"));
        Assert.Equal(Usual, await PlanAsync(maya.Id));
        Assert.Empty(result.GetProperty("left").EnumerateArray());
        Assert.Equal(1800, await factory.AsOrgAsync((db, _) => db.WorkItems.Where(t => t.OwnerId == maya.Id && t.Title == "Write the report").Select(t => t.EffortSeconds).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Undoing_a_move_to_next_week_restores_both_weeks_and_the_promise()
    {
        var maya = await MayaAsync("maya.undoweeks@example.com");
        await maya.Client.GetFromJsonAsync<JsonElement>("/api/week?start=2026-12-07", Ct);
        var before = await PlanAsync(maya.Id);
        var research = await factory.AsOrgAsync(async (db, org) =>
        {
            var id = await db.WorkItems.Where(t => t.OwnerId == maya.Id && t.Title == "Research pricing").Select(t => t.Id).SingleAsync(Ct);
            db.Commitments.Add(new Commitment { OrgId = org, WorkItemId = id, CommittedById = maya.Id, DueAt = Local("18:00").ToUniversalTime(), EstimateSeconds = 3600, CreatedAt = NineLocal });
            return id;
        });

        var response = await maya.Client.PostAsJsonAsync($"/api/tasks/{research}/move", new { start = Local("09:00", 4), reasonCode = "outOfOffice" }, Ct);
        response.EnsureSuccessStatusCode();
        await UndoAsync(maya.Client, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("undo"));

        Assert.Equal(before, await PlanAsync(maya.Id));
        var promise = await factory.AsOrgAsync((db, _) => db.Commitments.AsNoTracking().SingleAsync(c => c.WorkItemId == research, Ct));
        Assert.Equal((CommitmentState.Open, Local("18:00"), null), (promise.State, promise.DueAt, promise.ClosedAt));
    }

    [Fact]
    public async Task Adding_from_the_web_offers_undo_with_how_much_moved()
    {
        var maya = await MayaAsync("maya.undoweb@example.com");
        var created = await (await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Call the bank", effortSeconds = 3600, horizon = "today", rank = 95, planNow = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var undo = created.GetProperty("undo");
        Assert.True(undo.GetProperty("moved").GetInt32() >= 1);

        await UndoAsync(maya.Client, undo);
        Assert.Equal(Usual, await PlanAsync(maya.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Client.PostAsJsonAsync($"/api/plan/changes/{undo.GetProperty("id").GetGuid()}/undo", new { }, Ct)).StatusCode);

        // A day later it is too late.
        var again = (await (await maya.Client.PostAsJsonAsync("/api/tasks", new { title = "Call the bank again", effortSeconds = 3600, horizon = "today", rank = 95, planNow = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("undo");
        factory.Clock.Set(NineLocal.AddHours(25));
        Assert.Equal(HttpStatusCode.NotFound, (await maya.Client.PostAsJsonAsync($"/api/plan/changes/{again.GetProperty("id").GetGuid()}/undo", new { }, Ct)).StatusCode);
    }
}
