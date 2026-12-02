using System.Net;
using System.Net.Http.Json;
using Kept.Api.Sources.Sync;
using Kept.Api.Sources.Twenty;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Support tickets kept in Twenty (a custom zendeskTickets object) become work: a ticket waiting on us is its owner's
/// reply to write. Once it waits on the customer, is solved or changes hands, Kept suggests done; the customer's next
/// message is new work. Nobody's tickets wait, like unassigned tasks.
/// </summary>
public sealed class TwentyTicketsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private static string Ticket(string id, int number, string? owner, string name, string waitingOn = "US", string status = "OPEN",
        string waitingSince = "2026-12-07T08:00:00.000Z", string triage = "QUICK", string company = "c1")
    {
        var ownerJson = owner is null ? "null" : $"\"{owner}\"";
        return $$$"""
        {"id":"{{{id}}}","ticketNumber":{{{number}}},"name":"{{{name}}}","zendeskUrl":{"primaryLinkUrl":"https://help.example/agent/tickets/{{{number}}}"},
         "ownerId":{{{ownerJson}}},"status":"{{{status}}}","waitingOn":"{{{waitingOn}}}","waitingSince":"{{{waitingSince}}}",
         "openedAt":"2026-12-01T13:14:22.000Z","requesterName":"Darren","requesterEmail":"Darren@Vegaskings.example",
         "triage":"{{{triage}}}","triageReason":"Uploads inflated conversions; wants them reversed.","lastMessage":"Is this possible?",
         "companyId":"{{{company}}}","personId":null,"deletedAt":null,"createdAt":"2026-12-01T13:14:27.000Z"}
        """;
    }

    [Fact]
    public async Task Tickets_waiting_on_us_are_the_owners_work_and_a_new_customer_message_is_new_work()
    {
        var start = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        factory.Clock.Set(start);
        var admin = await _host.AdminAsync();
        var (_, abby) = await _host.MemberAsync("abby.tickets@example.com");
        var (_, brendon) = await _host.MemberAsync("brendon.tickets@example.com");

        _host.Twenty.Records["companies"] = ["""{"id":"c1","name":"Vegaskings","domainName":{"primaryLinkUrl":"vegaskings.example"},"accountOwnerId":null,"tier":"Key"}"""];
        _host.Twenty.Records["workspaceMembers"] =
        [
            """{"id":"m-abby","name":{"firstName":"Abby","lastName":"E"},"userEmail":"abby.tickets@example.com"}""",
            """{"id":"m-brendon","name":{"firstName":"Brendon","lastName":"S"},"userEmail":"brendon.tickets@example.com"}""",
        ];
        _host.Twenty.Records["zendeskTickets"] =
        [
            Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", triage: "CRITICAL"),
            Ticket("k2", 5720, null, "Where are my November numbers?"),
            // Not ours to act on now: the filter asks for waiting on us, and finished ones are dropped too.
            Ticket("k3", 5721, "m-abby", "Solved already", status: "SOLVED"),
        ];

        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);

        Assert.Contains(_host.Twenty.Calls, c => c.Object == "zendeskTickets" && c.Query == TwentyTickets.WaitingQuery);
        var (signals, items) = await StateAsync();
        Assert.Single(signals);

        var sos = signals.Single(s => s.UserId == abby);
        Assert.Equal((SignalKind.MessageAwaitingReply, SignalUrgency.High, "https://help.example/agent/tickets/5718"), (sos.Kind, sos.Urgency, sos.Url));
        Assert.Contains("https://crm.example/object/zendeskTicket/k1", sos.RelatedUrls);
        Assert.Equal(("Darren", "darren@vegaskings.example", "Vegaskings"), (sos.ActorName, sos.ActorKey, sos.Channel));
        Assert.Contains("Vegaskings (Key) · critical · Uploads inflated", sos.Snippet, StringComparison.Ordinal);
        var work = items.Single(w => w.Id == sos.WorkItemId);
        Assert.Equal((abby, "Reply on #5718 SOS - We made an error with an upload · Vegaskings"), (work.OwnerId, work.Title));

        // Abby replied on k1 (now waiting on the customer); Brendon took k2.
        _host.Twenty.Records["zendeskTickets"] =
        [
            Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", waitingOn: "CUSTOMER", triage: "CRITICAL"),
            Ticket("k2", 5720, "m-brendon", "Where are my November numbers?"),
        ];
        factory.Clock.Set(start.AddMinutes(6));
        await sync.RunDueAsync(Ct);
        (signals, items) = await StateAsync();
        Assert.True(signals.Single(s => s.Id == sos.Id).SuggestDone);
        Assert.Equal(brendon, items.Single(w => w.Id == signals.Single(s => s.UserId == brendon).WorkItemId).OwnerId);

        // Darren wrote back: waiting on us again, a new reply for Abby.
        _host.Twenty.Records["zendeskTickets"] =
        [
            Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", waitingSince: "2026-12-07T09:10:00.000Z", triage: "CRITICAL"),
            Ticket("k2", 5720, "m-brendon", "Where are my November numbers?"),
        ];
        factory.Clock.Set(start.AddMinutes(12));
        await sync.RunDueAsync(Ct);
        (signals, items) = await StateAsync();
        var again = signals.Single(s => s.UserId == abby && !s.ResolvedInSource);
        Assert.NotEqual(sos.Id, again.Id);
        // Abby hadn't confirmed the last reply done: the new message joins that work, and its "done?" is withdrawn.
        Assert.Equal((IntakeOutcome.Linked, sos.WorkItemId), (again.Outcome, again.WorkItemId));
        Assert.False(signals.Single(s => s.Id == sos.Id).SuggestDone);
        Assert.All(items, w => Assert.Equal(WorkStatus.Open, w.Status));

        // Once she marked that work done, the customer's next message is new work.
        await _host.AsOrgAsync(async (_, db) =>
            await db.WorkItems.Where(w => w.Id == sos.WorkItemId).ExecuteUpdateAsync(w => w.SetProperty(x => x.Status, WorkStatus.Done), Ct));
        _host.Twenty.Records["zendeskTickets"] =
            [Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", waitingSince: "2026-12-07T10:30:00.000Z", triage: "CRITICAL")];
        factory.Clock.Set(start.AddMinutes(18));
        await sync.RunDueAsync(Ct);
        (signals, items) = await StateAsync();
        var third = signals.Single(s => s.UserId == abby && !s.ResolvedInSource);
        Assert.Equal(IntakeOutcome.Created, third.Outcome);
        Assert.NotEqual(sos.WorkItemId, third.WorkItemId);
        Assert.Equal(abby, items.Single(w => w.Id == third.WorkItemId).OwnerId);
    }

    [Fact]
    public async Task A_bare_ticket_still_reads_and_a_workspace_without_tickets_reads_none()
    {
        factory.Clock.Set(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        using var doc = System.Text.Json.JsonDocument.Parse("""{"id":"k9","name":"","waitingOn":"US","status":"NEW","createdAt":"2026-12-01T08:00:00Z"}""");
        var s = TwentyTickets.ToSignal(doc.RootElement, Guid.NewGuid(), new TwentySettings("https://crm.example", "k", null, null), null);
        Assert.Equal(("Support ticket", "https://crm.example/object/zendeskTicket/k9", SignalUrgency.Normal), (s.Title, s.Url, s.Urgency));
        Assert.Equal("k9", TwentyTickets.RecordId(s.ExternalId));
        Assert.Null(await TwentyTickets.ReadAsync(new MissingTickets(), new TwentySettings("https://crm.example", "k", null, null), Ct));
    }

    /// <summary>Twenty answers 400 for an object the workspace doesn't have.</summary>
    private sealed class MissingTickets : ITwentyClient
    {
        public Task<TwentyPage> ListAsync(TwentySettings settings, string objectName, string? cursor, CancellationToken ct, string? query = null) =>
            throw new HttpRequestException("no such object", null, HttpStatusCode.BadRequest);
    }

    private Task<(List<IncomingSignal> Signals, List<WorkItem> Items)> StateAsync() => _host.AsOrgAsync(async (_, db) =>
    {
        var signals = await db.IncomingSignals.AsNoTracking().Where(s => s.Provider == "twenty" && s.ExternalId.StartsWith(TwentyTickets.IdPrefix)).ToListAsync(Ct);
        var ids = signals.Select(s => s.WorkItemId).OfType<Guid>().ToList();
        return (signals, await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id)).ToListAsync(Ct));
    });
}
