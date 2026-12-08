using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Planning;
using Kept.Api.Sources.Sync;
using Kept.Api.Tests.Sources;
using Kept.Core.Intake;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>
/// The morning cleanup: the person's open tasks past their deadline, settled one pick each. Ticket tasks ask Twenty
/// first; what is left unanswered comes back the next morning.
/// </summary>
public sealed class CleanupTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    /// <summary>Tuesday 8 December 2026, 10:00 UTC.</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    private static async Task<Guid> TaskAsync(HttpClient client, string title)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", new { title, effortSeconds = 1800 }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private Task DeadlineAsync(Guid task, DateTimeOffset at) => _host.AsOrgAsync(async (_, db) =>
        await db.WorkItems.Where(w => w.Id == task).ExecuteUpdateAsync(w => w.SetProperty(x => x.DeadlineAt, at), Ct));

    private Task<WorkItem> ItemAsync(Guid task) => _host.AsOrgAsync((_, db) => db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == task, Ct));

    private static async Task<JsonElement> CleanupAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/cleanup", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static List<Guid> Ids(JsonElement list) => [.. list.EnumerateArray().Select(t => t.GetProperty("id").GetGuid())];

    [Fact]
    public async Task Each_answer_takes_the_task_off_the_list_and_what_is_skipped_comes_back()
    {
        factory.Clock.Set(Now);
        var (client, me) = await _host.MemberAsync("noa.cleanup@example.com");
        var done = await TaskAsync(client, "Send the Q4 deal sheet");
        var still = await TaskAsync(client, "Reach out to Cipher Ads");
        var waiting = await TaskAsync(client, "Answer Lior about the SMS rates");
        var skipped = await TaskAsync(client, "Monthly payout check");
        var notYet = await TaskAsync(client, "Due tomorrow");
        await DeadlineAsync(done, Now.AddDays(-8));
        await DeadlineAsync(still, Now.AddDays(-5));
        await DeadlineAsync(waiting, Now.AddDays(-4));
        await DeadlineAsync(skipped, Now.AddDays(-2));
        await DeadlineAsync(notYet, Now.AddDays(1));

        var cleanup = await CleanupAsync(client);
        Assert.Equal([done, still, waiting, skipped], Ids(cleanup.GetProperty("tasks")));
        Assert.Empty(cleanup.GetProperty("closed").EnumerateArray());
        var days = cleanup.GetProperty("days").EnumerateArray().Select(d => DateOnly.Parse(d.GetString()!)).ToList();
        Assert.Equal(5, days.Count);
        Assert.All(days, d => Assert.True(d > DateOnly.FromDateTime(Now.UtcDateTime)));

        // The morning message counts them for its cleanup button.
        await _host.AsOrgAsync((_, db) =>
        {
            db.MorningMessages.Add(new MorningMessage { UserId = me, Date = DateOnly.FromDateTime(Now.UtcDateTime), Text = "Good morning", CreatedAt = Now });
            return Task.CompletedTask;
        });
        var morning = await client.GetFromJsonAsync<JsonElement>("/api/morning", Ct);
        Assert.Equal(4, morning.GetProperty("cleanup").GetInt32());

        // A day is required to go on with it, and it must be ahead.
        var invalid = await client.PostAsJsonAsync("/api/cleanup", new { answers = new[] { new { taskId = still, answer = "stillOn" } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var saved = await client.PostAsJsonAsync("/api/cleanup", new
        {
            answers = new object[]
            {
                new { taskId = done, answer = "done" },
                new { taskId = still, answer = "stillOn", day = days[0] },
                new { taskId = waiting, answer = "waiting", day = days[1] },
            },
        }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var result = await saved.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((1, 1, 1, 0, 1), (result.GetProperty("done").GetInt32(), result.GetProperty("moved").GetInt32(), result.GetProperty("waiting").GetInt32(),
            result.GetProperty("dropped").GetInt32(), result.GetProperty("skipped").GetInt32()));

        Assert.Equal(WorkStatus.Done, (await ItemAsync(done)).Status);
        var moved = await ItemAsync(still);
        Assert.Equal(WorkStatus.Open, moved.Status);
        Assert.True(moved.DeadlineAt > Now);
        var waits = await ItemAsync(waiting);
        Assert.Equal(WorkStatus.Waiting, waits.Status);
        Assert.True(waits.WaitingUntil > Now && waits.DeadlineAt > waits.WaitingUntil);

        // Only the skipped one is asked again; waiting work is off the plan.
        Assert.Equal([skipped], Ids((await CleanupAsync(client)).GetProperty("tasks")));
        Assert.Equal(1, (await client.GetFromJsonAsync<JsonElement>("/api/morning", Ct)).GetProperty("cleanup").GetInt32());
        await _host.AsOrgAsync(async (_, db) => Assert.False(await db.ScheduledBlocks.AnyAsync(b => b.WorkItemId == waiting && b.End > Now, Ct)));

        // Not relevant drops it.
        var drop = await client.PostAsJsonAsync("/api/cleanup", new { answers = new[] { new { taskId = skipped, answer = "notRelevant" } } }, Ct);
        Assert.Equal(HttpStatusCode.OK, drop.StatusCode);
        Assert.Equal(WorkStatus.Dropped, (await ItemAsync(skipped)).Status);

        // On the check-back day the plan opens it again, by its new deadline.
        factory.Clock.Set(waits.WaitingUntil!.Value.AddMinutes(5));
        await _host.AsOrgAsync(async (sp, _) => await sp.GetRequiredService<PlanningService>().PlanAsync(me, DateOnly.FromDateTime(waits.WaitingUntil.Value.UtcDateTime), ct: Ct));
        var back = await ItemAsync(waiting);
        Assert.Equal((WorkStatus.Open, null), (back.Status, back.WaitingUntil));
    }

    [Fact]
    public async Task Ticket_tasks_ask_Twenty_first()
    {
        factory.Clock.Set(Now);
        var admin = await _host.AdminAsync();
        var (abby, abbyId) = await _host.MemberAsync("abby.cleanup@example.com");
        _host.Twenty.Records["companies"] = ["""{"id":"c1","name":"Vegaskings","domainName":{"primaryLinkUrl":"vegaskings.example"},"accountOwnerId":null}"""];
        _host.Twenty.Records["workspaceMembers"] = ["""{"id":"m-abby","name":{"firstName":"Abby","lastName":"E"},"userEmail":"abby.cleanup@example.com"}"""];
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("k1", 6001, "m-abby", "Login loop on the portal"),
            TwentyTicketsTests.Ticket("k2", 6002, "m-abby", "Postback not firing"),
            TwentyTicketsTests.Ticket("k3", 6003, "m-abby", "Wrong currency on the report"),
        ];
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct)).StatusCode);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);

        var tasks = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.AsNoTracking()
            .Where(s => s.UserId == abbyId && s.Provider == "twenty" && s.WorkItemId != null)
            .ToDictionaryAsync(s => TwentyTickets(s.ExternalId), s => s.WorkItemId!.Value, Ct));
        Assert.Equal(3, tasks.Count);
        foreach (var id in tasks.Values)
        {
            await DeadlineAsync(id, Now.AddDays(-3));
        }

        // Since then: k1 was solved, k2 is the customer's move; k3 is still on us.
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("k1", 6001, "m-abby", "Login loop on the portal", status: "SOLVED"),
            TwentyTicketsTests.Ticket("k2", 6002, "m-abby", "Postback not firing", waitingOn: "CUSTOMER", status: "PENDING"),
            TwentyTicketsTests.Ticket("k3", 6003, "m-abby", "Wrong currency on the report"),
        ];

        var cleanup = await CleanupAsync(abby);
        Assert.Equal([tasks["k3"]], Ids(cleanup.GetProperty("tasks")));
        Assert.Equal([tasks["k1"]], Ids(cleanup.GetProperty("closed")));
        Assert.Equal("twenty", cleanup.GetProperty("tasks")[0].GetProperty("source").GetProperty("provider").GetString());
        Assert.Equal(WorkStatus.Done, (await ItemAsync(tasks["k1"])).Status);
        var pending = await ItemAsync(tasks["k2"]);
        Assert.Equal((WorkStatus.Waiting, null), (pending.Status, pending.WaitingUntil));

        // The customer wrote back: on us again, so the task waiting on it is open again.
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("k2", 6002, "m-abby", "Postback not firing", waitingSince: "2026-12-08T10:20:00.000Z"),
            TwentyTicketsTests.Ticket("k3", 6003, "m-abby", "Wrong currency on the report"),
        ];
        factory.Clock.Set(Now.AddMinutes(30));
        await sync.RunDueAsync(Ct);
        Assert.Equal(WorkStatus.Open, (await ItemAsync(tasks["k2"])).Status);
    }

    private static string TwentyTickets(string externalId) => Kept.Api.Sources.Twenty.TwentyTickets.RecordId(externalId);
}
