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
/// Support tickets kept in Twenty (a custom zendeskTickets object) become work: a ticket on us (NEW or OPEN, or waiting
/// on us) is its owner's. Interim replies keep the same work; once it is pending, solved or changes hands, Kept suggests
/// done, and the customer's next message is new work.
/// </summary>
public sealed class TwentyTicketsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    internal static string Ticket(string id, int number, string? owner, string name, string waitingOn = "US", string status = "OPEN",
        string waitingSince = "2026-12-07T08:00:00.000Z", string triage = "QUICK", string company = "c1", string openedAt = "2026-12-01T13:14:22.000Z")
    {
        var ownerJson = owner is null ? "null" : $"\"{owner}\"";
        return $$$"""
        {"id":"{{{id}}}","ticketNumber":{{{number}}},"name":"{{{name}}}","zendeskUrl":{"primaryLinkUrl":"https://help.example/agent/tickets/{{{number}}}"},
         "ownerId":{{{ownerJson}}},"status":"{{{status}}}","waitingOn":"{{{waitingOn}}}","waitingSince":"{{{waitingSince}}}",
         "openedAt":"{{{openedAt}}}","requesterName":"Darren","requesterEmail":"Darren@Vegaskings.example",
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
            // Not ours to act on now: solved, the customer's move, spam, or a blank row that is no Zendesk ticket.
            Ticket("k3", 5721, "m-abby", "Solved already", status: "SOLVED"),
            Ticket("k4", 5722, "m-abby", "Sent the report, waiting on them", waitingOn: "CUSTOMER", status: "PENDING"),
            Ticket("k5", 5723, "m-abby", "Signup notification", triage: "SPAM"),
            """{"id":"blank","ticketNumber":null,"name":"","ownerId":null,"status":null,"waitingOn":"US","deletedAt":null}""",
        ];

        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);

        Assert.Contains(_host.Twenty.Calls, c => c.Object == "zendeskTickets" && c.Query == TwentyTickets.OnUsQuery);
        var (signals, items) = await StateAsync();
        Assert.Single(signals);

        var sos = signals.Single(s => s.UserId == abby);
        Assert.Equal((SignalKind.MessageAwaitingReply, SignalUrgency.High, "https://help.example/agent/tickets/5718"), (sos.Kind, sos.Urgency, sos.Url));
        Assert.Contains("https://crm.example/object/zendeskTicket/k1", sos.RelatedUrls);
        Assert.Equal(("Darren", "darren@vegaskings.example", "Vegaskings"), (sos.ActorName, sos.ActorKey, sos.Channel));
        Assert.Contains("Vegaskings (Key) · critical · Uploads inflated", sos.Snippet, StringComparison.Ordinal);
        var work = items.Single(w => w.Id == sos.WorkItemId);
        Assert.Equal((abby, "Reply on #5718 SOS - We made an error with an upload · Vegaskings"), (work.OwnerId, work.Title));

        // Abby wrote "I'll check and come back to you": the customer's turn by who wrote last, but still OPEN, so still
        // the same work of hers.
        _host.Twenty.Records["zendeskTickets"] =
        [
            Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", waitingOn: "CUSTOMER", waitingSince: "2026-12-07T09:02:00.000Z", triage: "CRITICAL"),
            Ticket("k2", 5720, null, "Where are my November numbers?"),
        ];
        factory.Clock.Set(start.AddMinutes(3));
        await sync.RunDueAsync(Ct);
        (signals, _) = await StateAsync();
        var interim = Assert.Single(signals);
        Assert.Equal((sos.Id, false, false), (interim.Id, interim.ResolvedInSource, interim.SuggestDone));

        // Abby answered and set k1 pending; Brendon took k2.
        _host.Twenty.Records["zendeskTickets"] =
        [
            Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", waitingOn: "CUSTOMER", status: "PENDING", triage: "CRITICAL"),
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
    public void An_open_ticket_the_owner_wrote_last_on_is_theirs_to_follow_up()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(Ticket("k7", 5723, "m-abby", "Sub-affiliate reporting by cid", waitingOn: "CUSTOMER", triage: "LONG"));
        Assert.True(TwentyTickets.OnUs(doc.RootElement));
        var s = TwentyTickets.ToSignal(doc.RootElement, Guid.NewGuid(), new TwentySettings("https://crm.example", "k", null, null), null);
        Assert.Equal("Follow up on #5723 Sub-affiliate reporting by cid", s.ActionTitle);

        using var held = System.Text.Json.JsonDocument.Parse(Ticket("k8", 5724, "m-abby", "With the dev team", waitingOn: "INTERNAL", status: "DEV"));
        Assert.False(TwentyTickets.OnUs(held.RootElement));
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

/// <summary>
/// A ticket nobody owns for two working days (the company's week) is a task for whoever connected Twenty: give it an
/// owner. It is done once the ticket has one, or stops waiting on us.
/// </summary>
public sealed class UnownedTwentyTicketsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task A_ticket_nobody_owns_for_two_working_days_is_a_task_to_assign_for_whoever_connected_twenty()
    {
        // Monday 9:00. Old: opened last Tuesday. Fresh: opened this morning, due Wednesday.
        var monday = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        factory.Clock.Set(monday);
        var admin = await _host.AdminAsync();
        var (_, abby) = await _host.MemberAsync("abby.unowned@example.com");
        var dana = await _host.AsOrgAsync(async (_, db) => await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        var (week, zone) = await _host.AsOrgAsync(async (_, db) =>
        {
            var org = await db.Organisations.AsNoTracking().SingleAsync(Ct);
            return (org.Week(), Kept.Api.Sources.Policies.PolicyPeople.Zone(org.TimeZone));
        });

        _host.Twenty.Records["companies"] = ["""{"id":"c1","name":"Vegaskings","domainName":{"primaryLinkUrl":"vegaskings.example"},"accountOwnerId":null,"tier":null}"""];
        _host.Twenty.Records["workspaceMembers"] = ["""{"id":"m-abby","name":{"firstName":"Abby","lastName":"E"},"userEmail":"abby.unowned@example.com"}"""];
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("old", 5720, null, "Where are my November numbers?"),
            TwentyTicketsTests.Ticket("fresh", 5730, null, "Pixel question", openedAt: "2026-12-07T08:30:00.000Z"),
        ];
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct)).StatusCode);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);

        var (signals, items) = await StateAsync();
        var old = Assert.Single(signals);
        Assert.Equal(("assign-ticket:old", dana, SignalKind.ActionItem, SignalUrgency.High), (old.ExternalId, old.UserId, old.Kind, old.Urgency));
        Assert.Equal("https://crm.example/object/zendeskTicket/old", old.Url);
        Assert.Equal(TwentyTickets.UnownedDueAt(new DateTimeOffset(2026, 12, 1, 13, 14, 22, TimeSpan.Zero), week, zone), old.DueAt);
        var task = items.Single(w => w.Id == old.WorkItemId);
        Assert.Equal((dana, "Assign #5720 Where are my November numbers? · Vegaskings"), (task.OwnerId, task.Title));

        // Two working days after the fresh one opened, it is Dana's to assign too.
        var freshDue = TwentyTickets.UnownedDueAt(new DateTimeOffset(2026, 12, 7, 8, 30, 0, TimeSpan.Zero), week, zone);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 8, 30, 0, TimeSpan.Zero), freshDue);
        factory.Clock.Set(freshDue.AddMinutes(-10));
        await sync.RunDueAsync(Ct);
        Assert.Single((await StateAsync()).Signals);
        factory.Clock.Set(freshDue.AddMinutes(1));
        await sync.RunDueAsync(Ct);
        (signals, _) = await StateAsync();
        Assert.Equal(["assign-ticket:fresh", "assign-ticket:old"], signals.Select(s => s.ExternalId).Order().ToArray());

        // Dana gave the old one to Abby: her reply to write, and Dana's task is suggested done.
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("old", 5720, "m-abby", "Where are my November numbers?"),
            TwentyTicketsTests.Ticket("fresh", 5730, null, "Pixel question", openedAt: "2026-12-07T08:30:00.000Z"),
        ];
        factory.Clock.Set(freshDue.AddMinutes(7));
        await sync.RunDueAsync(Ct);
        (signals, _) = await StateAsync();
        Assert.True(signals.Single(s => s.ExternalId == "assign-ticket:old").SuggestDone);
        Assert.False(signals.Single(s => s.ExternalId == "assign-ticket:fresh").SuggestDone);
        var reply = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.AsNoTracking().SingleAsync(s => s.ExternalId.StartsWith("ticket:old:"), Ct));
        Assert.Equal(abby, reply.UserId);
    }

    private Task<(List<IncomingSignal> Signals, List<WorkItem> Items)> StateAsync() => _host.AsOrgAsync(async (_, db) =>
    {
        var signals = await db.IncomingSignals.AsNoTracking().Where(s => s.ExternalId.StartsWith(TwentyTickets.AssignPrefix)).ToListAsync(Ct);
        var ids = signals.Select(s => s.WorkItemId).OfType<Guid>().ToList();
        return (signals, await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id)).ToListAsync(Ct));
    });
}
