using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Agents;
using Kept.Core.Agents;
using Kept.Core.Intake;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>
/// Coding agents reporting their runs: agent_started finds the task only by an exact GitHub link, the hook's heartbeat
/// keeps the run working (idle after 15 quiet minutes), agent_finished hands it to the person for review, and only the
/// person marks it done.
/// </summary>
public sealed class AgentSessionTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Nine = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private async Task<(HttpClient Client, Guid Id, string Token)> PersonAsync(string email)
    {
        factory.Clock.Set(Nine);
        var (client, id) = await factory.MemberAsync(email);
        return (client, id, await client.TokenAsync("plan:read", "tasks:write"));
    }

    private static async Task<Guid> TaskAsync(HttpClient client, string title)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", new { title, effortSeconds = 3600 }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    /// <summary>The task came in from GitHub: its source is the issue, as the GitHub connector stores it.</summary>
    private Task LinkAsync(Guid task, string thread) => factory.AsOrgAsync((db, org) =>
    {
        db.WorkItemSources.Add(new WorkItemSource { OrgId = org, WorkItemId = task, Provider = SignalProviders.GitHub, ExternalId = "assigned:" + thread, ThreadId = thread });
        return Task.CompletedTask;
    });

    private static async Task<List<JsonElement>> AgentsOnCardAsync(HttpClient client, Guid task)
    {
        var panel = await client.GetFromJsonAsync<JsonElement>($"/api/tasks/{task}/panel", Ct);
        return [.. panel.GetProperty("agents").EnumerateArray()];
    }

    private async Task<HttpStatusCode> HeartbeatAsync(string token, string repo, string branch)
    {
        using var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await http.PostAsJsonAsync(AgentSessionsModule.HeartbeatPath, new { repo, branch }, Ct)).StatusCode;
    }

    private Task<List<AgentSession>> SessionsAsync(Guid task) =>
        factory.AsOrgAsync((db, _) => db.AgentSessions.AsNoTracking().Where(s => s.WorkItemId == task).OrderBy(s => s.StartedAt).ToListAsync(Ct));

    [Fact]
    public async Task An_issue_or_its_pr_finds_the_linked_task_and_the_run_shows_on_the_card()
    {
        var (client, _, token) = await PersonAsync("agent.match@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        await LinkAsync(fix, "acme/api#45");
        await using var mcp = await factory.McpAsync(token);

        var (started, error) = await mcp.CallAsync("agent_started", new { work = "https://github.com/Acme/API/issues/45", repo = "git@github.com:acme/api.git", branch = "fix-links" });
        Assert.False(error, started);
        Assert.StartsWith("Kept shows you working on \"Fix the broken partner links\" (acme/api, fix-links)", started);

        // The PR has the issue's number space: same task; same repo and branch: the same run.
        var (again, againError) = await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/pull/45", repo = "acme/api", branch = "fix-links" });
        Assert.False(againError, again);
        var session = Assert.Single(await SessionsAsync(fix));
        Assert.Equal(("acme/api", "fix-links", "acme/api#45"), (session.Repo, session.Branch, session.Thread));

        var card = Assert.Single(await AgentsOnCardAsync(client, fix));
        Assert.Equal(("working", "acme/api#45"), (card.GetProperty("state").GetString(), card.GetProperty("thread").GetString()));
    }

    [Fact]
    public async Task An_unlinked_issue_is_never_guessed_and_the_task_the_person_picks_keeps_the_link()
    {
        var (client, _, token) = await PersonAsync("agent.unlinked@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        await using var mcp = await factory.McpAsync(token);

        var (none, error) = await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/46", repo = "acme/api", branch = "fix-46" });
        Assert.True(error);
        Assert.Contains("No Kept task is linked to acme/api#46", none);
        Assert.Contains("\"Fix the broken partner links\"", none); // the person's open tasks, to pick from
        Assert.Empty(await SessionsAsync(fix));

        // The person picked it: the run starts and the issue is linked from now on.
        var (picked, pickedError) = await mcp.CallAsync("agent_started", new { work = "partner links", issue = "https://github.com/acme/api/issues/46", repo = "acme/api", branch = "fix-46" });
        Assert.False(pickedError, picked);
        var link = await factory.AsOrgAsync((db, _) => db.WorkItemSources.AsNoTracking().SingleAsync(s => s.WorkItemId == fix, Ct));
        Assert.Equal((SignalProviders.GitHub, "acme/api#46", AgentSessionService.LinkedPrefix + "acme/api#46"), (link.Provider, link.ThreadId, link.ExternalId));

        var (byUrl, byUrlError) = await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/46", repo = "acme/api", branch = "fix-46" });
        Assert.False(byUrlError, byUrl);
        Assert.Single(await SessionsAsync(fix));
    }

    [Fact]
    public async Task Be_and_fe_agents_run_side_by_side_and_a_branch_stays_on_one_task()
    {
        var (client, _, token) = await PersonAsync("agent.parallel@example.com");
        var feature = await TaskAsync(client, "Brand picker for TrafficKnights");
        var other = await TaskAsync(client, "Something else entirely");
        await LinkAsync(feature, "acme/api#7");
        await LinkAsync(feature, "acme/web#3");
        await using var mcp = await factory.McpAsync(token);

        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/7", repo = "acme/api", branch = "brands" })).IsError);
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/web/issues/3", repo = "acme/web", branch = "brands" })).IsError);
        Assert.Equal(2, (await AgentsOnCardAsync(client, feature)).Count(a => a.GetProperty("state").GetString() == "working"));

        // The api branch is on the brand picker: another task can't take it until that run finishes.
        var (taken, error) = await mcp.CallAsync("agent_started", new { work = "Something else entirely", repo = "acme/api", branch = "brands" });
        Assert.True(error);
        Assert.Contains("already on \"Brand picker for TrafficKnights\"", taken);
        Assert.Empty(await SessionsAsync(other));
    }

    [Fact]
    public async Task The_heartbeat_keeps_a_run_working_and_quiet_runs_turn_idle()
    {
        var (client, _, token) = await PersonAsync("agent.heartbeat@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        await LinkAsync(fix, "acme/api#45");
        await using var mcp = await factory.McpAsync(token);
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/45", repo = "acme/api", branch = "fix-links" })).IsError);

        factory.Clock.Set(Nine.AddMinutes(10));
        Assert.Equal(HttpStatusCode.NoContent, await HeartbeatAsync(token, "https://github.com/acme/api", "fix-links"));
        Assert.Equal(Nine.AddMinutes(10), Assert.Single(await SessionsAsync(fix)).LastSeenAt);
        factory.Clock.Set(Nine.AddMinutes(24));
        Assert.Equal("working", Assert.Single(await AgentsOnCardAsync(client, fix)).GetProperty("state").GetString());

        // 15 quiet minutes: idle, by itself.
        factory.Clock.Set(Nine.AddMinutes(26));
        Assert.Equal("idle", Assert.Single(await AgentsOnCardAsync(client, fix)).GetProperty("state").GetString());

        // No run on that branch: 404 (the hook ignores it). A read-only token can't report. Someone else's token never reaches this run.
        Assert.Equal(HttpStatusCode.NotFound, await HeartbeatAsync(token, "acme/api", "other-branch"));
        var readOnly = await client.TokenAsync("plan:read");
        Assert.Equal(HttpStatusCode.Forbidden, await HeartbeatAsync(readOnly, "acme/api", "fix-links"));
        var (_, _, stranger) = await PersonAsync("agent.stranger@example.com");
        factory.Clock.Set(Nine.AddMinutes(40));
        Assert.Equal(HttpStatusCode.NotFound, await HeartbeatAsync(stranger, "acme/api", "fix-links"));
        Assert.Equal(Nine.AddMinutes(10), Assert.Single(await SessionsAsync(fix)).LastSeenAt);
    }

    [Fact]
    public async Task Finishing_hands_the_task_to_the_person_for_review_and_only_they_mark_it_done()
    {
        var (client, id, token) = await PersonAsync("agent.finish@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        var plain = await TaskAsync(client, "Plain task without agents");
        await LinkAsync(fix, "acme/api#45");
        await using var mcp = await factory.McpAsync(token);
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/45", repo = "acme/api", branch = "fix-links" })).IsError);

        factory.Clock.Set(Nine.AddMinutes(40));
        var (finished, error) = await mcp.CallAsync("agent_finished", new { repo = "acme/api", branch = "fix-links", summary = "Links rebuilt from the partner feed.", pull_request = "https://github.com/acme/api/pull/52" });
        Assert.False(error, finished);
        Assert.Contains("now waits for the person's review", finished);

        var card = Assert.Single(await AgentsOnCardAsync(client, fix));
        Assert.Equal(("finished", "Links rebuilt from the partner feed.", "https://github.com/acme/api/pull/52"),
            (card.GetProperty("state").GetString(), card.GetProperty("summary").GetString(), card.GetProperty("pullRequestUrl").GetString()));
        var push = await factory.AsOrgAsync((db, _) => db.Notifications.AsNoTracking().SingleAsync(n => n.UserId == id && n.Key.StartsWith("agent:"), Ct));
        Assert.Equal((NotificationType.NeedsYou, "Fix the broken partner links", "Agent finished · review: Links rebuilt from the partner feed."), (push.Type, push.Title, push.Body));
        // Its branch is free again; finishing twice has nothing to finish.
        Assert.True((await mcp.CallAsync("agent_finished", new { repo = "acme/api", branch = "fix-links", summary = "again" })).IsError);

        // The agent can't mark it done: only the person, in Kept. A task no agent touched still can be.
        var (refused, refusedError) = await mcp.CallAsync("update_status", new { task = fix.ToString(), status = "done" });
        Assert.True(refusedError);
        Assert.Contains("only the person marks it done", refused);
        Assert.Equal(WorkStatus.Open, await factory.AsOrgAsync((db, _) => db.WorkItems.Where(w => w.Id == fix).Select(w => w.Status).SingleAsync(Ct)));
        Assert.False((await mcp.CallAsync("update_status", new { task = plain.ToString(), status = "done" })).IsError);
        // The person does, in Kept.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/tasks/{fix}/done", null, Ct)).StatusCode);
    }

    private static async Task<List<JsonElement>> AgentDayAsync(HttpClient client, string date) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/agent-runs?date={date}", Ct)).GetProperty("runs").EnumerateArray()];

    private static (DateTimeOffset? From, DateTimeOffset? To) PartOf(JsonElement run) => (
        run.GetProperty("dayFrom").ValueKind == JsonValueKind.Null ? null : run.GetProperty("dayFrom").GetDateTimeOffset(),
        run.GetProperty("dayTo").ValueKind == JsonValueKind.Null ? null : run.GetProperty("dayTo").GetDateTimeOffset());

    [Fact]
    public async Task Each_day_shows_the_part_of_a_run_heard_on_it_with_quiet_gaps_left_out()
    {
        // Malta: Monday 7 December 09:00 local is 08:00 UTC.
        var (client, _, token) = await PersonAsync("agent.days@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        await LinkAsync(fix, "acme/api#45");
        await using var mcp = await factory.McpAsync(token);
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/45", repo = "acme/api", branch = "fix-links" })).IsError);
        factory.Clock.Set(Nine.AddMinutes(10));
        await HeartbeatAsync(token, "acme/api", "fix-links");
        // Quiet for 50 minutes, then back: a new span. Tuesday morning it goes on.
        factory.Clock.Set(Nine.AddMinutes(60));
        await HeartbeatAsync(token, "acme/api", "fix-links");
        factory.Clock.Set(Nine.AddDays(1).AddMinutes(30));
        await HeartbeatAsync(token, "acme/api", "fix-links");
        var spans = Assert.Single(await SessionsAsync(fix)).Spans;
        Assert.Equal([new AgentSpan(Nine, Nine.AddMinutes(10)), new AgentSpan(Nine.AddMinutes(60), Nine.AddMinutes(60)), new AgentSpan(Nine.AddDays(1).AddMinutes(30), Nine.AddDays(1).AddMinutes(30))], spans);

        var monday = Assert.Single(await AgentDayAsync(client, "2026-12-07"));
        Assert.Equal((fix, "Fix the broken partner links"), (monday.GetProperty("taskId").GetGuid(), monday.GetProperty("taskTitle").GetString()));
        Assert.Equal(((DateTimeOffset?)Nine, (DateTimeOffset?)Nine.AddMinutes(60)), PartOf(monday));
        var tuesday = Assert.Single(await AgentDayAsync(client, "2026-12-08"));
        Assert.Equal(((DateTimeOffset?)Nine.AddDays(1).AddMinutes(30), (DateTimeOffset?)Nine.AddDays(1).AddMinutes(30)), PartOf(tuesday));
        Assert.Equal("working", tuesday.GetProperty("state").GetString());
        // Before it started: nothing. Only your own agents: a teammate sees none of it.
        Assert.Empty(await AgentDayAsync(client, "2026-12-06"));
        var (stranger, _, _) = await PersonAsync("agent.days.other@example.com");
        Assert.Empty(await AgentDayAsync(stranger, "2026-12-07"));
    }

    [Fact]
    public async Task A_quiet_run_shows_without_a_part_until_its_task_is_done()
    {
        var (client, _, token) = await PersonAsync("agent.quiet@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        await LinkAsync(fix, "acme/api#45");
        await using var mcp = await factory.McpAsync(token);
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/45", repo = "acme/api", branch = "fix-links" })).IsError);
        factory.Clock.Set(Nine.AddMinutes(40));
        Assert.False((await mcp.CallAsync("agent_finished", new { repo = "acme/api", branch = "fix-links", summary = "Done.", pull_request = "https://github.com/acme/api/pull/52" })).IsError);

        // Wednesday: finished Monday, waiting for review. A line: no part of the day.
        factory.Clock.Set(Nine.AddDays(2));
        var wednesday = Assert.Single(await AgentDayAsync(client, "2026-12-09"));
        Assert.Equal(("finished", (DateTimeOffset?)null), (wednesday.GetProperty("state").GetString(), PartOf(wednesday).From));

        // Reviewed and marked done on Wednesday: it still shows that day, never after.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/tasks/{fix}/done", null, Ct)).StatusCode);
        Assert.Single(await AgentDayAsync(client, "2026-12-09"));
        Assert.Empty(await AgentDayAsync(client, "2026-12-10"));
        // Monday keeps what happened.
        Assert.Equal(((DateTimeOffset?)Nine, (DateTimeOffset?)Nine.AddMinutes(40)), PartOf(Assert.Single(await AgentDayAsync(client, "2026-12-07"))));
    }

    [Fact]
    public async Task Add_task_with_a_github_url_links_it_and_never_makes_a_second_task_for_it()
    {
        var (client, id, token) = await PersonAsync("agent.addtask@example.com");
        await using var mcp = await factory.McpAsync(token);
        var (added, error) = await mcp.CallAsync("add_task", new { title = "Fix kept#163", why = "Two tasks for one issue.", effort_minutes = 30, source_url = "https://github.com/haimbell/Kept/issues/163" });
        Assert.False(error, added);
        var task = await factory.AsOrgAsync((db, _) => db.WorkItems.AsNoTracking().SingleAsync(w => w.OwnerId == id, Ct));
        var link = await factory.AsOrgAsync((db, _) => db.WorkItemSources.AsNoTracking().SingleAsync(s => s.WorkItemId == task.Id, Ct));
        Assert.Equal((SignalProviders.GitHub, "haimbell/kept#163", AgentSessionService.LinkedPrefix + "haimbell/kept#163"), (link.Provider, link.ThreadId, link.ExternalId));

        // The same issue again, as another agent would add it: that task, not a new one.
        var (again, againError) = await mcp.CallAsync("add_task", new { title = "Handle kept#163", why = "Same issue.", effort_minutes = 30, source_url = "https://github.com/haimbell/kept/issues/163#issuecomment-1" });
        Assert.False(againError, again);
        Assert.StartsWith("\"Fix kept#163\" is already the task for haimbell/kept#163, so no new task was added.", again);
        Assert.Equal(1, await factory.AsOrgAsync((db, _) => db.WorkItems.CountAsync(w => w.OwnerId == id, Ct)));

        // And agent_started finds it by the URL.
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/haimbell/kept/issues/163", repo = "haimbell/kept", branch = "fix-163" })).IsError);
    }

    [Fact]
    public async Task Agent_started_names_the_task_that_points_to_an_unlinked_issue()
    {
        var (client, _, token) = await PersonAsync("agent.points@example.com");
        var fix = await TaskAsync(client, "Retry failed payouts");
        await TaskAsync(client, "Something else");
        // From before #183: add_task kept only the URL.
        await factory.AsOrgAsync(async (db, _) => (await db.WorkItems.SingleAsync(w => w.Id == fix, Ct)).SourceUrl = "https://github.com/acme/api/issues/60");
        await using var mcp = await factory.McpAsync(token);

        var (named, error) = await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/60", repo = "acme/api", branch = "fix-60" });
        Assert.True(error);
        Assert.Contains("\"Retry failed payouts\" points to it", named);
        Assert.DoesNotContain("add_task", named);
    }

    [Fact]
    public async Task My_agents_shows_one_row_per_task_its_latest_run()
    {
        var (client, _, token) = await PersonAsync("agent.pertask@example.com");
        var fix = await TaskAsync(client, "Fix the broken partner links");
        await LinkAsync(fix, "acme/api#45");
        await using var mcp = await factory.McpAsync(token);
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/45", repo = "acme/api", branch = "try-1" })).IsError);
        Assert.False((await mcp.CallAsync("agent_finished", new { repo = "acme/api", branch = "try-1", summary = "First go." })).IsError);
        factory.Clock.Set(Nine.AddMinutes(30));
        Assert.False((await mcp.CallAsync("agent_started", new { work = "https://github.com/acme/api/issues/45", repo = "acme/api", branch = "try-2" })).IsError);

        var run = Assert.Single(await AgentDayAsync(client, "2026-12-07"));
        Assert.Equal(("try-2", "working", true), (run.GetProperty("branch").GetString(), run.GetProperty("state").GetString(), run.GetProperty("taskOpen").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, run.GetProperty("doneInSource").ValueKind);
    }

    [Theory]
    [InlineData("https://github.com/Acme/API/issues/45", "acme/api#45")]
    [InlineData("https://github.com/acme/api/pull/12/files", "acme/api#12")]
    [InlineData("https://github.com/acme/api", null)]
    [InlineData("https://gitlab.com/acme/api/issues/45", null)]
    [InlineData("Fix the links", null)]
    public void Only_a_github_issue_or_pr_url_is_a_thread(string url, string? thread) => Assert.Equal(thread, AgentSessionService.ThreadOf(url));

    [Theory]
    [InlineData("acme/api", "acme/api")]
    [InlineData("https://github.com/Acme/API.git", "acme/api")]
    [InlineData("git@github.com:acme/api.git", "acme/api")]
    [InlineData("api", null)]
    public void A_repo_is_owner_and_name(string repo, string? expected) => Assert.Equal(expected, AgentSessionService.RepoOf(repo));
}
