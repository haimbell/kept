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
/// Issue #183: a task tied to a GitHub issue or PR by a link made in Kept (agent_started's link, add_task's URL, the PR
/// agent_finished reported) looks done when the issue closes or the PR merges, by webhook or by polling. Kept suggests
/// done once; the person confirms. Nothing is ever marked done for them.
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

    private Task<HttpResponseMessage> CloseAsync(GitHubIssue item, GitHubUser by, bool merge = false)
    {
        var at = Now.AddMinutes(-1);
        var closed = item with { Closed = true, ClosedAt = at, MergedAt = merge ? at : null, UpdatedAt = at };
        return item.PullRequest
            ? _host.DeliverAsync("pull_request", new { action = "closed", pull_request = GitHubHost.IssueObject(closed), sender = GitHubHost.User(by), repository = Repo })
            : _host.DeliverAsync("issues", new { action = "closed", issue = GitHubHost.IssueObject(closed), sender = GitHubHost.User(by), repository = Repo });
    }

    [Fact]
    public async Task A_merged_pr_an_agent_reported_looks_done_once_and_the_person_confirms_it()
    {
        await AppAsync();
        var (client, _) = await _host.MemberAsync("ari.linked@example.com");
        var task = await TaskAsync(client, "Partner links break on renewal");
        var token = await client.TokenAsync("plan:read", "tasks:write");
        await using var mcp = await factory.McpAsync(token);

        // The person picked the task for issue #45 (agent_started keeps the link); the agent finished with PR #52.
        Assert.False((await mcp.CallAsync("agent_started", new { work = "Partner links", issue = "https://github.com/halden/api/issues/45", repo = "halden/api", branch = "fix-45" })).IsError);
        Assert.False((await mcp.CallAsync("agent_finished", new { repo = "halden/api", branch = "fix-45", summary = "Links rebuilt.", pull_request = "https://github.com/halden/api/pull/52" })).IsError);

        // Someone merges PR #52 (it closes #45 too): the task looks done, once, and stays open.
        var dana = GitHub.Person(2101, "dana-linked-gh", "Dana Levi");
        var pr = FakeGitHub.Issue("halden/api", 52, "Rebuild partner links", dana, Now.AddHours(-1), pr: true);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(pr, dana, merge: true)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CloseAsync(FakeGitHub.Issue("halden/api", 45, "Partner links break", dana, Now.AddHours(-3)), dana)).StatusCode);
        var suggestion = Assert.Single(await SuggestionsAsync(task));
        Assert.Equal((GitHubLinkedWork.LinkedId("halden/api#52"), "Rebuild partner links", true), (suggestion.ExternalId, suggestion.Title, suggestion.ResolvedInSource));
        Assert.Equal(WorkStatus.Open, await StatusAsync(task));

        // The Incoming card offers Mark done; My agents says merged and points at the same suggestion.
        var card = Assert.Single(await _host.IncomingAsync(client), i => i.GetProperty("suggestDone").GetBoolean());
        Assert.Equal(suggestion.Id, card.GetProperty("id").GetGuid());
        var run = Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/agent-runs?date={Now:yyyy-MM-dd}", Ct)).GetProperty("runs").EnumerateArray());
        Assert.Equal(("merged", suggestion.Id, true), (run.GetProperty("doneInSource").GetString(), run.GetProperty("doneSignalId").GetGuid(), run.GetProperty("taskOpen").GetBoolean()));

        // The person confirms: done, and nothing suggests it any more.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/incoming/{suggestion.Id}/done", null, Ct)).StatusCode);
        Assert.Equal(WorkStatus.Done, await StatusAsync(task));
        Assert.Empty(await SuggestionsAsync(task));
    }

    [Fact]
    public async Task A_task_tied_only_by_its_url_or_an_older_runs_pr_looks_done_and_keeps_the_link()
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
        await CloseAsync(FakeGitHub.Issue("halden/api", 60, "Payouts fail on retry", dana, Now.AddHours(-4)), dana);
        await CloseAsync(FakeGitHub.Issue("halden/api", 61, "CSV export", dana, Now.AddHours(-4), pr: true), dana, merge: true);

        Assert.Single(await SuggestionsAsync(byUrl));
        Assert.Single(await SuggestionsAsync(byPr));
        Assert.Empty(await SuggestionsAsync(other)); // #600 isn't #60
        var links = await _host.AsOrgAsync((_, db) => db.WorkItemSources.AsNoTracking().Where(s => s.WorkItemId == byUrl || s.WorkItemId == byPr)
            .Select(s => s.ExternalId).Distinct().OrderBy(s => s).ToListAsync(Ct));
        Assert.Equal(["linked:halden/api#60", "linked:halden/api#61"], links);
    }

    [Fact]
    public async Task Polling_sees_a_linked_issue_closed_without_webhooks()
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

        // Still open on GitHub: nothing. Closed: the next sync suggests done; later syncs don't again.
        await _host.SyncAsync(client, connection);
        Assert.Empty(await SuggestionsAsync(task));
        GitHub.Add(issue with { Closed = true, ClosedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-5), ClosedBy = me });
        factory.Clock.Set(Now.AddMinutes(6));
        await _host.SyncAsync(client, connection);
        var suggestion = Assert.Single(await SuggestionsAsync(task));
        Assert.Equal(GitHubLinkedWork.LinkedId("halden/api#70"), suggestion.ExternalId);
        factory.Clock.Set(Now.AddMinutes(6));
        await _host.SyncAsync(client, connection);
        Assert.Single(await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.WorkItemId == task).ToListAsync(Ct)));
        Assert.Equal(WorkStatus.Open, await StatusAsync(task));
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
