using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Sync;
using Kept.Api.Sources.Twenty;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Twenty tasks become work in Kept, read-only, through the org's Twenty connection: an open task assigned to someone
/// in Kept is their work (due date, client and tier, a link back), and when it is done, deleted or reassigned in
/// Twenty Kept suggests done. Assignees who aren't in Kept are ignored. Tasks are read every few minutes; companies and
/// people stay on the CRM interval.
/// </summary>
public sealed class TwentyTasksTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private static string Task(string id, string? assignee, string title, string status = "TODO", string? due = null, string targets = "[]", string createdBy = "m-dana")
    {
        var dueJson = due is null ? "null" : $"\"{due}\"";
        var assigneeJson = assignee is null ? "null" : $"\"{assignee}\"";
        return $$$"""
        {"id":"{{{id}}}","title":"{{{title}}}","bodyV2":{"markdown":"Price for 40 seats.\nUse the new sheet."},"status":"{{{status}}}",
         "dueAt":{{{dueJson}}},"assigneeId":{{{assigneeJson}}},
         "createdAt":"2026-12-06T10:00:00.000Z","updatedAt":"2026-12-06T11:00:00.000Z","deletedAt":null,
         "createdBy":{"source":"MANUAL","workspaceMemberId":"{{{createdBy}}}","name":"Dana Levi","context":{}},
         "taskTargets":{{{targets}}}}
        """;
    }

    [Fact]
    public async Task Assigned_tasks_become_work_and_done_deleted_or_reassigned_ones_are_suggested_done()
    {
        var start = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        factory.Clock.Set(start);
        var admin = await _host.AdminAsync();
        var (_, maya) = await _host.MemberAsync("maya.twenty@example.com");
        var (_, noah) = await _host.MemberAsync("noah.twenty@example.com");

        _host.Twenty.Records["companies"] =
        [
            """{"id":"c1","name":"Brightpath","domainName":{"primaryLinkUrl":"brightpath.example"},"accountOwnerId":null,"tier":"Key"}""",
            """{"id":"c2","name":"Northwind","domainName":{"primaryLinkUrl":"northwind.example"},"accountOwnerId":null,"tier":null}""",
        ];
        _host.Twenty.Records["people"] =
            ["""{"id":"p1","name":{"firstName":"Ana","lastName":"Ruiz"},"emails":{"primaryEmail":"ana@northwind.example","additionalEmails":[]},"companyId":"c2"}"""];
        _host.Twenty.Records["workspaceMembers"] =
        [
            """{"id":"m-dana","name":{"firstName":"Dana","lastName":"Levi"},"userEmail":"dana@example.com"}""",
            """{"id":"m-maya","name":{"firstName":"Maya","lastName":"Cohen"},"userEmail":"Maya.Twenty@example.com"}""",
            """{"id":"m-noah","name":{"firstName":"Noah","lastName":"Bar"},"userEmail":"noah.twenty@example.com"}""",
            """{"id":"m-out","name":{"firstName":"Out","lastName":"Sider"},"userEmail":"someone@elsewhere.example"}""",
        ];
        _host.Twenty.Records["tasks"] =
        [
            // New Twenty names its targets targetCompanyId…; older versions companyId…: both count.
            Task("t1", "m-maya", "Send the renewal quote", due: "2026-12-09T15:00:00.000Z", targets: """[{"id":"x1","taskId":"t1","targetCompanyId":"c1","targetPersonId":null}]"""),
            Task("t2", "m-maya", "Call about onboarding", status: "IN_PROGRESS", targets: """[{"id":"x2","taskId":"t2","personId":"p1"}]"""),
            Task("t3", "m-out", "Someone else's work"),
            Task("t4", "m-noah", "Check the contract"),
            Task("t5", null, "Nobody's yet"),
            Task("t6", "m-maya", "Finished already", status: "DONE"),
        ];

        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await SourcesHost.Json(saved);
        var connectionId = body.GetProperty("id").GetGuid();
        Assert.True(body.GetProperty("twenty").GetProperty("tasks").GetProperty("enabled").GetBoolean());

        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);

        // Only open tasks are asked for, with their targets.
        Assert.Contains(_host.Twenty.Calls, c => c.Object == "tasks" && c.Query == TwentyTasks.OpenQuery);
        Assert.Contains("depth=1", TwentyTasks.OpenQuery, StringComparison.Ordinal);

        var (signals, items) = await StateAsync();
        Assert.Equal(["task:t1", "task:t2", "task:t4"], signals.Select(s => s.ExternalId).Order().ToArray());
        var t1 = signals.Single(s => s.ExternalId == "task:t1");
        Assert.Equal((maya, "https://crm.example/object/task/t1", SignalKind.ActionItem), (t1.UserId, t1.Url, t1.Kind));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.Zero), t1.DueAt);
        Assert.Equal("Brightpath", t1.Channel);
        Assert.Contains("Brightpath (Key)", t1.Snippet, StringComparison.Ordinal);
        Assert.Contains("\"tier\":\"Key\"", t1.HintsJson, StringComparison.Ordinal);
        Assert.Equal("Dana Levi", t1.ActorName);

        var quote = items.Single(w => w.Id == t1.WorkItemId);
        Assert.Equal((maya, "Send the renewal quote · Brightpath", "https://crm.example/object/task/t1"), (quote.OwnerId, quote.Title, quote.SourceUrl));
        Assert.Equal(t1.DueAt, quote.DeadlineAt);
        Assert.Equal(TimeClass.DeadlineBound, quote.TimeClass);

        // Linked to a person: the client is the person's company.
        var t2 = signals.Single(s => s.ExternalId == "task:t2");
        Assert.Equal("Call about onboarding · Northwind", items.Single(w => w.Id == t2.WorkItemId).Title);
        Assert.Contains("in progress", t2.Snippet, StringComparison.Ordinal);
        Assert.Equal(noah, signals.Single(s => s.ExternalId == "task:t4").UserId);
        Assert.All(signals, s => Assert.Equal(IntakeOutcome.Created, s.Outcome));

        // The Connections screen: tasks on, five open, three of them for people in Kept.
        var tasks = await TasksDtoAsync(admin, connectionId);
        Assert.Equal((true, 5, 3), (tasks.GetProperty("enabled").GetBoolean(), tasks.GetProperty("open").GetInt32(), tasks.GetProperty("assigned").GetInt32()));

        // Next pass in five minutes reads tasks again, not every company and person.
        var next = await _host.AsOrgAsync(async (_, db) => await db.JobLeases.Where(j => j.Key == JobLease.SyncKey(connectionId)).Select(j => j.NextRunAt).SingleAsync(Ct));
        Assert.Equal(start.AddMinutes(5), next);
        var companyReads = _host.Twenty.Calls.Count(c => c.Object == "companies");

        // In Twenty: t1 done, t2 deleted, t4 handed from Noah to Maya.
        _host.Twenty.Records["tasks"] =
        [
            Task("t1", "m-maya", "Send the renewal quote", status: "DONE"),
            Task("t3", "m-out", "Someone else's work"),
            Task("t4", "m-maya", "Check the contract"),
            Task("t5", null, "Nobody's yet"),
        ];
        factory.Clock.Set(start.AddMinutes(6));
        await sync.RunDueAsync(Ct);
        Assert.Equal(companyReads, _host.Twenty.Calls.Count(c => c.Object == "companies"));

        (signals, items) = await StateAsync();
        Assert.True(signals.Single(s => s.ExternalId == "task:t1").ResolvedInSource);
        Assert.True(signals.Single(s => s.ExternalId == "task:t1").SuggestDone);
        Assert.True(signals.Single(s => s.ExternalId == "task:t2").SuggestDone);
        Assert.True(signals.Single(s => s.ExternalId == "task:t4" && s.UserId == noah).SuggestDone);
        var handed = signals.Single(s => s.ExternalId == "task:t4" && s.UserId == maya);
        Assert.False(handed.ResolvedInSource);
        Assert.Equal(maya, items.Single(w => w.Id == handed.WorkItemId).OwnerId);
        // Suggested, not done: the person confirms.
        Assert.All(items, w => Assert.Equal(WorkStatus.Open, w.Status));
        tasks = await TasksDtoAsync(admin, connectionId);
        Assert.Equal((3, 1), (tasks.GetProperty("open").GetInt32(), tasks.GetProperty("assigned").GetInt32()));

        // Turned off for the org: tasks aren't read, and the CRM interval is back.
        var off = await admin.PutAsJsonAsync("/api/connections/twenty/tasks", new { enabled = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False((await TasksDtoAsync(admin, connectionId)).GetProperty("enabled").GetBoolean());
        var taskReads = _host.Twenty.Calls.Count(c => c.Object == "tasks");
        factory.Clock.Set(start.AddMinutes(12));
        Assert.Null((await sync.RunNowAsync(JobLease.SyncKey(connectionId), Ct)).Error);
        Assert.Equal(taskReads, _host.Twenty.Calls.Count(c => c.Object == "tasks"));
        next = await _host.AsOrgAsync(async (_, db) => await db.JobLeases.Where(j => j.Key == JobLease.SyncKey(connectionId)).Select(j => j.NextRunAt).SingleAsync(Ct));
        Assert.Equal(start.AddMinutes(42), next);

        // Only an admin switches it.
        var (member, _) = await _host.MemberAsync("not.admin.twenty@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync("/api/connections/twenty/tasks", new { enabled = true }, Ct)).StatusCode);
    }

    private async Task<JsonElement> TasksDtoAsync(HttpClient admin, Guid connectionId)
    {
        var connections = await admin.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        return connections.GetProperty("org").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == connectionId).GetProperty("twenty").GetProperty("tasks");
    }

    private Task<(List<IncomingSignal> Signals, List<WorkItem> Items)> StateAsync() => _host.AsOrgAsync(async (_, db) =>
    {
        var signals = await db.IncomingSignals.AsNoTracking().Where(s => s.Provider == "twenty").ToListAsync(Ct);
        var ids = signals.Select(s => s.WorkItemId).OfType<Guid>().ToList();
        return (signals, await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id)).ToListAsync(Ct));
    });
}

/// <summary>The pieces without a database: where links point and how the cursor reads.</summary>
public sealed class TwentyTaskMappingTests
{
    [Theory]
    [InlineData("https://api.twenty.com", "https://app.twenty.com/object/task/t1")]
    [InlineData("https://crm.example.com/", "https://crm.example.com/object/task/t1")]
    [InlineData("http://localhost:3000", "http://localhost:3000/object/task/t1")]
    public void Links_open_the_task_in_twentys_app(string baseUrl, string expected) =>
        Assert.Equal(expected, new TwentySettings(baseUrl, "k", null, null).RecordUrl("task", "t1"));

    [Fact]
    public void Settings_saved_before_tasks_existed_have_tasks_on() =>
        Assert.True(TwentySettings.FromJson("""{"baseUrl":"https://crm.example","apiKey":"k","tierField":null,"tierMap":null}""").TasksEnabled);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-12-07T09:00:00Z")]
    [InlineData("{not json")]
    public void An_old_or_broken_cursor_means_read_everything(string? cursor) => Assert.Null(TwentySyncState.Parse(cursor).CrmAt);

    [Fact]
    public void A_task_without_a_title_or_client_still_reads()
    {
        using var doc = JsonDocument.Parse("""{"id":"t9","title":"","status":null,"dueAt":null,"createdAt":"2026-12-01T08:00:00Z","updatedAt":"2026-12-01T08:00:00Z"}""");
        var s = TwentyTasks.ToSignal(doc.RootElement, "t9", Guid.NewGuid(), new TwentySettings("https://crm.example", "k", null, null), null, null);
        Assert.Equal(("Untitled task", "Untitled task", "Task in Twenty", (DateTimeOffset?)null), (s.Title, s.ActionTitle, s.Snippet, s.DueAt));
        Assert.Equal("task:t9", s.ExternalId);
    }
}
