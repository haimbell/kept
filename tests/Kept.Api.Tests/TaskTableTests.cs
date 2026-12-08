using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Agents;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>
/// The tasks table (issue #145): all of the person's own tasks with where they came from, when they're next planned, their
/// latest agent run and last activity. Open and waiting tasks all, closed ones only from the last 30 days, nobody else's.
/// </summary>
public sealed class TaskTableTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<Dictionary<string, JsonElement>> TableAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement[]>("/api/tasks/table", Ct))!.ToDictionary(r => r.GetProperty("title").GetString()!);

    [Fact]
    public async Task Lists_my_tasks_with_source_agent_and_activity_and_leaves_out_old_closed_work_and_others()
    {
        factory.Clock.Set(DateTimeOffset.UtcNow); // tasks stamp CreatedAt from the real clock
        var dana = await factory.ManagerAsync();
        var (maya, mayaId) = await factory.MemberAsync("maya.table@example.com");

        var mine = await CreateAsync(maya, new { title = "Table · write the release notes", effortSeconds = 3600 });
        var given = await CreateAsync(dana, new { title = "Table · audit export", ownerId = mayaId, effortSeconds = 3600 });
        var done = await CreateAsync(maya, new { title = "Table · reply to Brightpath", effortSeconds = 900 });
        var old = await CreateAsync(maya, new { title = "Table · old dropped doc", effortSeconds = 900 });
        await CreateAsync(dana, new { title = "Table · Dana's own", effortSeconds = 900 });
        (await maya.PostAsJsonAsync($"/api/tasks/{done}/status", new { status = "done" }, Ct)).EnsureSuccessStatusCode();
        (await maya.PostAsJsonAsync($"/api/tasks/{old}/status", new { status = "dropped" }, Ct)).EnsureSuccessStatusCode();

        var heard = factory.Clock.GetUtcNow().AddMinutes(5);
        await factory.AsOrgAsync(async (db, org) =>
        {
            db.AgentSessions.Add(new AgentSession
            {
                OrgId = org, UserId = mayaId, WorkItemId = mine, Repo = "haimbell/kept", Branch = "release-notes", Client = "Claude Code",
                StartedAt = heard.AddMinutes(-2), LastSeenAt = heard,
            });
            var dropped = await db.WorkItems.SingleAsync(w => w.Id == old, Ct);
            dropped.UpdatedAt = factory.Clock.GetUtcNow().AddDays(-40);
        });

        var rows = await TableAsync(maya);

        Assert.Contains("Table · write the release notes", rows.Keys);
        Assert.Contains("Table · reply to Brightpath", rows.Keys);
        Assert.DoesNotContain("Table · old dropped doc", rows.Keys);
        Assert.DoesNotContain("Table · Dana's own", rows.Keys);

        var notes = rows["Table · write the release notes"];
        Assert.Equal("open", notes.GetProperty("status").GetString());
        Assert.False(notes.GetProperty("awaitingReply").GetBoolean());
        var agent = notes.GetProperty("agent");
        Assert.Equal(("working", "Claude Code"), (agent.GetProperty("state").GetString(), agent.GetProperty("client").GetString()));
        var activity = notes.GetProperty("activity");
        Assert.Equal(("agent", "agent"), (activity.GetProperty("kind").GetString(), activity.GetProperty("by").GetString()));

        var audit = rows["Table · audit export"];
        Assert.True(audit.GetProperty("awaitingReply").GetBoolean());
        Assert.Contains(audit.GetProperty("sources").EnumerateArray(),
            s => s.GetProperty("kind").GetString() == "person" && s.GetProperty("label").GetString() == "Dana Levi");
        Assert.Equal(JsonValueKind.Null, audit.GetProperty("agent").ValueKind);
        Assert.Equal(("person", "Dana Levi"), (audit.GetProperty("activity").GetProperty("by").GetString(), audit.GetProperty("activity").GetProperty("name").GetString()));

        var brightpath = rows["Table · reply to Brightpath"];
        Assert.Equal("done", brightpath.GetProperty("status").GetString());
        Assert.Equal(("completed", "you"), (brightpath.GetProperty("activity").GetProperty("kind").GetString(), brightpath.GetProperty("activity").GetProperty("by").GetString()));
    }

    [Fact]
    public async Task Planned_for_is_the_next_stored_block()
    {
        // Tasks stamp CreatedAt from the real clock. Whole seconds: Postgres keeps microseconds, the clock has 100 ns ticks.
        var now = DateTimeOffset.UtcNow;
        factory.Clock.Set(now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)));
        var (maya, mayaId) = await factory.MemberAsync("maya.planned@example.com");
        var task = await CreateAsync(maya, new { title = "Table · planned one", effortSeconds = 3600 });
        var at = factory.Clock.GetUtcNow().AddHours(3);
        await factory.AsOrgAsync((db, org) =>
        {
            db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = org, UserId = mayaId, WorkItemId = task, Start = at.AddDays(1), End = at.AddDays(1).AddHours(1) });
            db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = org, UserId = mayaId, WorkItemId = task, Start = at, End = at.AddHours(1) });
            return Task.CompletedTask;
        });

        var row = (await TableAsync(maya))["Table · planned one"];
        Assert.Equal(at, row.GetProperty("plannedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Needs_sign_in()
    {
        var response = await factory.CreateClient().GetAsync("/api/tasks/table", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
