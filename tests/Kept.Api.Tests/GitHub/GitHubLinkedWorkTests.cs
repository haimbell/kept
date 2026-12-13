using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.GitHub;
using Kept.Core.Agents;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.GitHub;

/// <summary>
/// Issues #183 and #192: a task tied to a GitHub issue or PR by a link made in Kept (agent_started's link, add_task's URL,
/// the PR agent_finished reported) is closed by Kept when the PR merges or the issue is closed as completed, by webhook or
/// by polling, and Today lists it under "Closed for you" with Undo. Closed as not planned, or unmerged, Kept only
/// suggests done and the person decides. Only GitHub's state decides, never what an agent says.
/// </summary>
public sealed class GitHubLinkedWorkTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly GitHubHost _host = GitHubHost.For(factory);

    private FakeGitHub GitHub => _host.GitHub;

    private DateTimeOffset Now => factory.Clock.GetUtcNow();

    private static readonly object Repo = GitHubHost.Repo("halden/api");

    private async Task AppAsync()
    {
        factory.NextMondayMorning();
        var admin = await _host.AdminAsync();
        await _host.CreateAppAsync(admin, "code-" + Guid.NewGuid().ToString("N"));
    }

    private static async Task<Guid> TaskAsync(HttpClient client, string title)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", new { title, effortSeconds = 3600 }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private Task<WorkStatus> StatusAsync(Guid task) => _host.AsOrgAsync((_, db) => db.WorkItems.Where(w => w.Id == task).Select(w => w.Status).SingleAsync(Ct));

    private Task<List<IncomingSignal>> SuggestionsAsync(Guid task) =>
        _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.WorkItemId == task && s.SuggestDone).ToListAsync(Ct));

    private Task<HttpResponseMessage> CloseAsync(GitHubIssue item, GitHubUser by, bool merge = false, string? reason = null)
    {
        var at = Now.AddMinutes(-1);
        var closed = item with { Closed = true, ClosedAt = at, MergedAt = merge ? at : null, UpdatedAt = at, StateReason = reason };
        return item.PullRequest
            ? _host.DeliverAsync("pull_request", new { action = "closed", pull_request = GitHubHost.IssueObject(closed), sender = GitHubHost.User(by), repository = Repo })
            : _host.DeliverAsync("issues", new { action = "closed", issue = GitHubHost.IssueObject(closed), sender = GitHubHost.User(by), repository = Repo });
    }

    private static async Task<List<JsonElement>> ClosedForYouAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/github/closed", Ct)).GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task A_merged_pr_an_agent_reported_closes_its_task_and_undo_opens_it_again()
    {
        await AppAsync();
        var (client, _) = await _host.MemberAsync("ari.linked@example.com");
        var task = await TaskAsync(client, "Partner links break on renewal");
        var token = await client.TokenAsync("plan:read", "tasks:write");
        await using var mcp = await factory.McpAsync(token);

        // The person picked the task for issue #45 (agent_started keeps the link); the agent finished with PR #52. What
        // the agent says changes nothing: the task stays open until GitHub says the work is finished.
        Assert.False((await mcp.CallAsync("agent_started", new { work = "Partner links", issue = "https://github.com/halden/api/issues/45", repo = "halden/api", branch = "fix-45" })).IsError);
        Assert.False((await mcp.CallAsync("agent_finished", new { repo = "halden/api", branch = "fix-45", summary = "Links rebuilt.", pull_request = "https://github.com/halden/api/pull/52" })).IsError);
        Assert.Equal(WorkStatus.Open, await StatusAsync(task));

        // Someone merges PR #52 (it closes #45 too): Kept closes the task, with nothing to confirm.
        var dana = GitHub.Person(2101, "dana-linked-gh", "Dana Levi");
        var pr = FakeGitHub.Issue("halden/api", 52, "Rebuild partner links", dana, Now.AddHours(-1), pr: true);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(pr, dana, merge: true)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(FakeGitHub.Issue("halden/api", 45, "Partner links break", dana, Now.AddHours(-3)), dana)).StatusCode);
        Assert.Equal(WorkStatus.Done, await StatusAsync(task));
        Assert.Empty(await SuggestionsAsync(task));
        var history = await _host.AsOrgAsync((_, db) => db.PlanEvents.AsNoTracking().Where(e => e.WorkItemId == task && e.Kind == PlanEventKind.Completed).ToListAsync(Ct));
        Assert.Equal(("Done in GitHub", Kept.Api.Intake.IntakeService.DoneInSourceReason), (Assert.Single(history).Reason, history[0].ReasonCode));

        // Today: "Closed for you" lists it, and My agents has nothing waiting on the person for it.
        var closed = Assert.Single(await ClosedForYouAsync(client));
        Assert.Equal((task, "Partner links break on renewal", "merged", "https://github.com/halden/api/pull/52"),
            (closed.GetProperty("id").GetGuid(), closed.GetProperty("title").GetString(), closed.GetProperty("closedAs").GetString(), closed.GetProperty("url").GetString()));
        var run = Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/agent-runs?date={Now:yyyy-MM-dd}", Ct)).GetProperty("runs").EnumerateArray());
        Assert.Equal((false, JsonValueKind.Null), (run.GetProperty("taskOpen").GetBoolean(), run.GetProperty("doneInSource").ValueKind));

        // Undo: open again as it was, gone from the line, and the same close delivered again doesn't close it again.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/github/closed/{task}/undo", null, Ct)).StatusCode);
        Assert.Equal(WorkStatus.Open, await StatusAsync(task));
        Assert.Empty(await ClosedForYouAsync(client));
        await CloseAsync(pr, dana, merge: true);
        Assert.Equal(WorkStatus.Open, await StatusAsync(task));
        Assert.Empty(await SuggestionsAsync(task));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/github/closed/{task}/undo", null, Ct)).StatusCode);

        // Nobody else can undo it.
        var (other, _) = await _host.MemberAsync("bo.linked@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/github/closed/{Guid.NewGuid()}/undo", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Not_planned_or_unmerged_only_suggests_done_until_finished_work_closes_it()
    {
        await AppAsync();
        var (client, id) = await _host.MemberAsync("eli.linked@example.com");
        var exportTask = await TaskAsync(client, "Old CSV export");
        var bannerTask = await TaskAsync(client, "Renewal banner");
        await _host.AsOrgAsync(async (_, db) =>
        {
            (await db.WorkItems.SingleAsync(w => w.Id == exportTask, Ct)).SourceUrl = "https://github.com/halden/api/issues/80";
            db.AgentSessions.Add(new AgentSession
            {
                UserId = id, WorkItemId = bannerTask, Repo = "halden/api", Branch = "banner", StartedAt = Now.AddHours(-3), LastSeenAt = Now.AddHours(-2),
                FinishedAt = Now.AddHours(-2), PullRequestUrl = "https://github.com/halden/api/pull/81",
            });
            db.AgentSessions.Add(new AgentSession
            {
                UserId = id, WorkItemId = exportTask, Repo = "halden/api", Branch = "export", StartedAt = Now.AddHours(-3), LastSeenAt = Now.AddHours(-2),
                FinishedAt = Now.AddHours(-2), PullRequestUrl = "https://github.com/halden/api/pull/82",
            });
            return 0;
        });

        var dana = GitHub.Person(2104, "dana-notplanned-gh", "Dana Levi");
        await CloseAsync(FakeGitHub.Issue("halden/api", 80, "CSV export", dana, Now.AddHours(-4)), dana, reason: "not_planned");
        await CloseAsync(FakeGitHub.Issue("halden/api", 81, "Banner", dana, Now.AddHours(-4), pr: true), dana);
        Assert.Equal((WorkStatus.Open, WorkStatus.Open), (await StatusAsync(exportTask), await StatusAsync(bannerTask)));
        Assert.Equal("not_planned", GitHubConnector.ClosedAsOf(Assert.Single(await SuggestionsAsync(exportTask)).HintsJson));
        Assert.Equal("unmerged", GitHubConnector.ClosedAsOf(Assert.Single(await SuggestionsAsync(bannerTask)).HintsJson));
        Assert.Empty(await ClosedForYouAsync(client));

        // The export task's other PR merges: finished work closes it, though another thread only suggested it.
        await CloseAsync(FakeGitHub.Issue("halden/api", 82, "Export v2", dana, Now.AddHours(-4), pr: true), dana, merge: true);
        Assert.Equal((WorkStatus.Done, WorkStatus.Open), (await StatusAsync(exportTask), await StatusAsync(bannerTask)));
        Assert.Empty(await SuggestionsAsync(exportTask));
        Assert.Equal(exportTask, Assert.Single(await ClosedForYouAsync(client)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_task_tied_only_by_its_url_or_an_older_runs_pr_is_closed_and_keeps_the_link()
    {
        await AppAsync();
        var (client, id) = await _host.MemberAsync("bea.linked@example.com");
        var byUrl = await TaskAsync(client, "Retry failed payouts");
        var byPr = await TaskAsync(client, "Payout CSV export");
        var other = await TaskAsync(client, "Something else");
        // From before #183: add_task kept only the URL, agent_finished only the session's PR.
        await _host.AsOrgAsync(async (_, db) =>
        {
            (await db.WorkItems.SingleAsync(w => w.Id == byUrl, Ct)).SourceUrl = "https://github.com/Halden/API/issues/60";
            (await db.WorkItems.SingleAsync(w => w.Id == other, Ct)).SourceUrl = "https://github.com/halden/api/issues/600";
            db.AgentSessions.Add(new AgentSession
            {
                UserId = id, WorkItemId = byPr, Repo = "halden/api", Branch = "csv", StartedAt = Now.AddHours(-3), LastSeenAt = Now.AddHours(-2),
                FinishedAt = Now.AddHours(-2), PullRequestUrl = "https://github.com/halden/api/pull/61/files",
            });
            return 0;
        });

        var dana = GitHub.Person(2102, "dana-url-gh", "Dana Levi");
        await CloseAsync(FakeGitHub.Issue("halden/api", 60, "Payouts fail on retry", dana, Now.AddHours(-4)), dana, reason: "completed");
        await CloseAsync(FakeGitHub.Issue("halden/api", 61, "CSV export", dana, Now.AddHours(-4), pr: true), dana, merge: true);

        Assert.Equal(WorkStatus.Done, await StatusAsync(byUrl));
        Assert.Equal(WorkStatus.Done, await StatusAsync(byPr));
        Assert.Equal(WorkStatus.Open, await StatusAsync(other)); // #600 isn't #60
        var links = await _host.AsOrgAsync((_, db) => db.WorkItemSources.AsNoTracking().Where(s => s.WorkItemId == byUrl || s.WorkItemId == byPr)
            .Select(s => s.ExternalId).Distinct().OrderBy(s => s).ToListAsync(Ct));
        Assert.Equal(["linked:halden/api#60", "linked:halden/api#61"], links);
        Assert.Equal(["completed", "merged"], (await ClosedForYouAsync(client)).Select(c => c.GetProperty("closedAs").GetString()).Order());
    }

    [Fact]
    public async Task Polling_sees_a_linked_issue_completed_without_webhooks()
    {
        await AppAsync();
        var me = GitHub.Person(1201, "cal-gh", "Cal Cohen");
        var (client, _) = await _host.MemberAsync("cal-gh@example.com");
        var connection = await _host.ConnectedAsync(client, "cal-gh");
        var dana = GitHub.Person(2103, "dana-poll-linked-gh", "Dana Levi");
        var issue = GitHub.Add(FakeGitHub.Issue("halden/api", 70, "Webhook retries pile up", dana, Now.AddHours(-2)));
        await using var mcp = await factory.McpAsync(await client.TokenAsync("plan:read", "tasks:write"));
        var (added, error) = await mcp.CallAsync("add_task", new { title = "Cap webhook retries", why = "They pile up.", effort_minutes = 60, source_url = issue.Url });
        Assert.False(error, added);
        var task = await _host.AsOrgAsync((_, db) => db.WorkItems.Where(w => w.Title == "Cap webhook retries").Select(w => w.Id).SingleAsync(Ct));

        // Still open on GitHub: nothing. Completed: the next sync closes the task; later syncs add nothing.
        await _host.SyncAsync(client, connection);
        Assert.Equal(WorkStatus.Open, await StatusAsync(task));
        GitHub.Add(issue with { Closed = true, ClosedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-5), ClosedBy = me, StateReason = "completed" });
        factory.Clock.Set(Now.AddMinutes(6));
        await _host.SyncAsync(client, connection);
        Assert.Equal(WorkStatus.Done, await StatusAsync(task));
        var signal = Assert.Single(await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.WorkItemId == task).ToListAsync(Ct)));
        Assert.Equal((GitHubLinkedWork.LinkedId("halden/api#70"), false), (signal.ExternalId, signal.SuggestDone));
        factory.Clock.Set(Now.AddMinutes(6));
        await _host.SyncAsync(client, connection);
        Assert.Single(await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.WorkItemId == task).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Suggestions_from_before_are_settled_once_by_the_same_rule()
    {
        await AppAsync();
        GitHub.Person(1202, "gil-gh", "Gil Cohen");
        var (client, id) = await _host.MemberAsync("gil-gh@example.com");
        var connection = await _host.ConnectedAsync(client, "gil-gh");
        var dana = GitHub.Person(2105, "dana-sweep-gh", "Dana Levi");
        var at = Now.AddDays(-2);
        GitHub.Add(FakeGitHub.Issue("halden/api", 91, "Old completed issue", dana, at.AddHours(-5)) with { Closed = true, ClosedAt = at, UpdatedAt = at });
        GitHub.Add(FakeGitHub.Issue("halden/api", 92, "Old not planned issue", dana, at.AddHours(-5)) with { Closed = true, ClosedAt = at, UpdatedAt = at, StateReason = "not_planned" });
        var merged = await TaskAsync(client, "Merged a while ago");
        var completed = await TaskAsync(client, "Closed a while ago, completed");
        var notPlanned = await TaskAsync(client, "Closed a while ago, not planned");
        var keptOpen = await TaskAsync(client, "Merged, but the person kept it open");

        // What #183 left: "closed in GitHub · Mark done", the merged ones known, the closed ones not how.
        await _host.AsOrgAsync(async (_, db) =>
        {
            void Suggested(Guid task, int number, string closedAs, bool suggest = true) => db.IncomingSignals.Add(new IncomingSignal
            {
                UserId = id, ConnectionId = connection, Provider = "github", Kind = SignalKind.Other, ExternalId = GitHubLinkedWork.LinkedId($"halden/api#{number}"),
                ThreadId = $"halden/api#{number}", Url = $"https://github.com/halden/api/issues/{number}", Title = $"#{number}", OccurredAt = at, ResolvedInSource = true,
                ResolvedAt = at, Outcome = IntakeOutcome.Linked, WorkItemId = task, SuggestDone = suggest, HintsJson = $$"""{"closedAs":"{{closedAs}}"}""",
            });
            Suggested(merged, 90, "merged");
            Suggested(completed, 91, "closed");
            Suggested(notPlanned, 92, "closed");
            Suggested(keptOpen, 93, "merged", suggest: false);
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        await _host.SyncAsync(client, connection);
        Assert.Equal([WorkStatus.Done, WorkStatus.Done, WorkStatus.Open, WorkStatus.Open],
            [await StatusAsync(merged), await StatusAsync(completed), await StatusAsync(notPlanned), await StatusAsync(keptOpen)]);
        Assert.Equal("not_planned", GitHubConnector.ClosedAsOf(Assert.Single(await SuggestionsAsync(notPlanned)).HintsJson));
        Assert.Equal(["Closed a while ago, completed", "Merged a while ago"], (await ClosedForYouAsync(client)).Select(c => c.GetProperty("title").GetString()).Order());
        // Done when GitHub closed it, not now; Kept closed it today.
        var doneAt = await _host.AsOrgAsync((_, db) => db.WorkItems.Where(w => w.Id == merged).Select(w => w.CompletedAt).SingleAsync(Ct));
        Assert.Equal(at, doneAt);

        // Once: the next sync asks GitHub nothing more about them.
        var reads = GitHub.IssueReads;
        factory.Clock.Set(Now.AddMinutes(6));
        await _host.SyncAsync(client, connection);
        Assert.Equal(reads, GitHub.IssueReads);
    }

    [Fact]
    public void Long_lists_are_checked_in_turns()
    {
        var all = Enumerable.Range(0, 25).Select(i => $"a/b#{i}").ToList();
        var start = new DateTimeOffset(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);
        var seen = Enumerable.Range(0, 5).SelectMany(i => GitHubConnector.InTurn(all, start.AddMinutes(5 * i), 10)).ToHashSet();
        Assert.Equal(25, seen.Count);
        Assert.Equal(all.Take(10), GitHubConnector.InTurn([.. all.Take(10)], start, 10));
    }
}
