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
/// on us) is its owner's. Interim replies keep the same work; once it is pending or solved the owner's work is done, at
/// the time it left; once it changes hands or is deleted, Kept suggests done. The customer's next message is new work.
/// </summary>
public sealed class TwentyTicketsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    internal static string Ticket(string id, int number, string? owner, string name, string waitingOn = "US", string status = "OPEN",
        string waitingSince = "2026-12-07T08:00:00.000Z", string triage = "QUICK", string company = "c1", string openedAt = "2026-12-01T13:14:22.000Z",
        string? updatedAt = null)
    {
        var ownerJson = owner is null ? "null" : $"\"{owner}\"";
        var updated = updatedAt is null ? "" : $"\"zendeskUpdatedAt\":\"{updatedAt}\",";
        return $$$"""
        {"id":"{{{id}}}","ticketNumber":{{{number}}},"name":"{{{name}}}","zendeskUrl":{"primaryLinkUrl":"https://help.example/agent/tickets/{{{number}}}"},
         "ownerId":{{{ownerJson}}},"status":"{{{status}}}","waitingOn":"{{{waitingOn}}}","waitingSince":"{{{waitingSince}}}",
         "openedAt":"{{{openedAt}}}","requesterName":"Darren","requesterEmail":"Darren@Vegaskings.example",
         "triage":"{{{triage}}}","triageReason":"Uploads inflated conversions; wants them reversed.","lastMessage":"Is this possible?",
         {{{updated}}}"companyId":"{{{company}}}","personId":null,"deletedAt":null,"createdAt":"2026-12-01T13:14:27.000Z"}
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

        Assert.Equal(WorkStatus.Open, items.Single(w => w.Id == sos.WorkItemId).Status);

        // Abby answered and her reply set k1 pending at 09:05 (the poll only sees it at 09:06); Brendon took k2.
        var leftAt = start.AddMinutes(5);
        _host.Twenty.Records["zendeskTickets"] =
        [
            Ticket("k1", 5718, "m-abby", "SOS - We made an error with an upload", waitingOn: "CUSTOMER", status: "PENDING", triage: "CRITICAL",
                updatedAt: "2026-12-07T09:05:00.000Z"),
            Ticket("k2", 5720, "m-brendon", "Where are my November numbers?"),
        ];
        factory.Clock.Set(start.AddMinutes(6));
        await sync.RunDueAsync(Ct);
        (signals, items) = await StateAsync();
        var left = signals.Single(s => s.Id == sos.Id);
        Assert.Equal((true, false, leftAt), (left.ResolvedInSource, left.SuggestDone, left.ResolvedAt));
        Assert.Equal(brendon, items.Single(w => w.Id == signals.Single(s => s.UserId == brendon).WorkItemId).OwnerId);

        // Her work is done, at the time it left, with nothing to confirm.
        var done = items.Single(w => w.Id == sos.WorkItemId);
        Assert.Equal((WorkStatus.Done, leftAt), (done.Status, done.CompletedAt));
        var (events, blocks) = await _host.AsOrgAsync(async (_, db) => (
            await db.PlanEvents.AsNoTracking().Where(e => e.WorkItemId == done.Id && e.Kind == PlanEventKind.Completed).ToListAsync(Ct),
            await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == done.Id).ToListAsync(Ct)));
        var completed = Assert.Single(events);
        Assert.Equal((abby, "Done in Twenty", Kept.Api.Intake.IntakeService.DoneInSourceReason, leftAt), (completed.UserId, completed.Reason, completed.ReasonCode, completed.At));
        // Today: a done block ending when it left, as long as its estimate; nothing of it planned after.
        var block = Assert.Single(blocks);
        Assert.Equal((leftAt.AddSeconds(-done.EffectiveEffortSeconds), leftAt), (block.Start, block.End));

        var abbyClient = await _host.LoginAsync("abby.tickets@example.com");
        var day = await abbyClient.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/day?date=2026-12-07", Ct);
        var shown = day.GetProperty("blocks").EnumerateArray().Single(b => b.GetProperty("task").ValueKind == System.Text.Json.JsonValueKind.Object
            && b.GetProperty("task").GetProperty("id").GetGuid() == done.Id);
        Assert.True(shown.GetProperty("task").GetProperty("done").GetBoolean());
        Assert.Equal(leftAt, shown.GetProperty("end").GetDateTimeOffset());

        // Incoming: done in Twenty, no "Mark done" to answer.
        var incoming = await abbyClient.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/incoming", Ct);
        var row = incoming.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == sos.Id);
        Assert.Equal((true, false, "done"), (row.GetProperty("resolvedInSource").GetBoolean(), row.GetProperty("suggestDone").GetBoolean(),
            row.GetProperty("work").GetProperty("status").GetString()));

        // Darren wrote back: waiting on us again, new work for Abby; the reply she sent stays done.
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
        Assert.Equal(IntakeOutcome.Created, again.Outcome);
        Assert.NotEqual(sos.WorkItemId, again.WorkItemId);
        Assert.Equal((abby, WorkStatus.Open), (items.Single(w => w.Id == again.WorkItemId).OwnerId, items.Single(w => w.Id == again.WorkItemId).Status));
        Assert.Equal(WorkStatus.Done, items.Single(w => w.Id == sos.WorkItemId).Status);
    }

    [Fact]
    public void A_ticket_left_when_zendesk_last_updated_it_never_before_its_stretch_began_nor_after_now()
    {
        var began = new DateTimeOffset(2026, 12, 9, 3, 50, 0, TimeSpan.Zero);
        var now = began.AddMinutes(20);
        DateTimeOffset Left(string fields)
        {
            using var doc = System.Text.Json.JsonDocument.Parse("{" + fields + "}");
            return TwentyTickets.LeftAt(doc.RootElement, began, now);
        }

        Assert.Equal(began.AddSeconds(538), Left("\"zendeskUpdatedAt\":\"2026-12-09T03:58:58Z\",\"updatedAt\":\"2026-12-09T03:59:30Z\""));
        Assert.Equal(began.AddMinutes(9), Left("\"updatedAt\":\"2026-12-09T03:59:00Z\""));
        Assert.Equal(began, Left("\"zendeskUpdatedAt\":\"2026-12-08T10:00:00Z\""));
        Assert.Equal(now, Left("\"zendeskUpdatedAt\":\"2026-12-09T05:00:00Z\""));
        Assert.Equal(now, Left(""));

        Assert.Equal(began, TwentyTickets.Began($"ticket:k1:{began.UtcTicks}"));
        Assert.Null(TwentyTickets.Began("assign-ticket:k1"));
        Assert.Null(TwentyTickets.Began("ticket:k1"));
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

/// <summary>
/// A ticket that leaves its owner some other way than their own reply (given to someone else, or deleted) is not theirs
/// to have finished: Kept only suggests done, and their work stays open until they say. One re-triaged as spam was never
/// work: it is dropped, not done.
/// </summary>
public sealed class TwentyTicketHandoverTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task A_ticket_given_to_someone_else_or_deleted_is_only_suggested_done()
    {
        var start = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        factory.Clock.Set(start);
        var admin = await _host.AdminAsync();
        var (_, carla) = await _host.MemberAsync("carla.handover@example.com");
        var (_, dev) = await _host.MemberAsync("dev.handover@example.com");
        _host.Twenty.Records["companies"] = ["""{"id":"c1","name":"Vegaskings","domainName":{"primaryLinkUrl":"vegaskings.example"},"accountOwnerId":null,"tier":null}"""];
        _host.Twenty.Records["workspaceMembers"] =
        [
            """{"id":"m-carla","name":{"firstName":"Carla","lastName":"H"},"userEmail":"carla.handover@example.com"}""",
            """{"id":"m-dev","name":{"firstName":"Dev","lastName":"H"},"userEmail":"dev.handover@example.com"}""",
        ];
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("h1", 5801, "m-carla", "Postback missing", waitingSince: "2026-12-08T08:00:00.000Z"),
            TwentyTicketsTests.Ticket("h2", 5802, "m-carla", "Duplicate ticket", waitingSince: "2026-12-08T08:00:00.000Z"),
            TwentyTicketsTests.Ticket("h3", 5803, "m-carla", "Wrong currency", waitingSince: "2026-12-08T08:00:00.000Z"),
        ];
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct)).StatusCode);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);
        Assert.Equal(3, (await SignalsOfAsync(carla)).Count);

        // Dev took h1 and set it pending; h2 was deleted; h3 went to Dev and is still on us.
        _host.Twenty.Records["zendeskTickets"] =
        [
            TwentyTicketsTests.Ticket("h1", 5801, "m-dev", "Postback missing", waitingOn: "CUSTOMER", status: "PENDING", updatedAt: "2026-12-08T09:04:00.000Z"),
            TwentyTicketsTests.Ticket("h3", 5803, "m-dev", "Wrong currency", waitingSince: "2026-12-08T08:00:00.000Z"),
        ];
        factory.Clock.Set(start.AddMinutes(6));
        await sync.RunDueAsync(Ct);
        var signals = await SignalsOfAsync(carla);
        Assert.All(signals, s => Assert.Equal((true, true), (s.ResolvedInSource, s.SuggestDone)));
        var ids = signals.Select(s => s.WorkItemId).OfType<Guid>().ToList();
        var statuses = await _host.AsOrgAsync(async (_, db) => await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id)).Select(w => w.Status).ToListAsync(Ct));
        Assert.Equal(3, statuses.Count);
        Assert.All(statuses, s => Assert.Equal(WorkStatus.Open, s));
        Assert.Contains(await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.AsNoTracking().Where(s => s.UserId == dev).Select(s => s.ExternalId).ToListAsync(Ct)),
            e => e.StartsWith("ticket:h3:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_ticket_re_triaged_as_spam_drops_the_owners_work_instead_of_marking_it_done()
    {
        var start = new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
        factory.Clock.Set(start);
        var admin = await _host.AdminAsync();
        var (_, erin) = await _host.MemberAsync("erin.spam@example.com");
        _host.Twenty.Records["companies"] = ["""{"id":"c1","name":"Vegaskings","domainName":{"primaryLinkUrl":"vegaskings.example"},"accountOwnerId":null,"tier":null}"""];
        _host.Twenty.Records["workspaceMembers"] = ["""{"id":"m-erin","name":{"firstName":"Erin","lastName":"S"},"userEmail":"erin.spam@example.com"}"""];
        _host.Twenty.Records["zendeskTickets"] = [TwentyTicketsTests.Ticket("s1", 5901, "m-erin", "Win a free cruise", waitingSince: "2026-12-09T08:30:00.000Z")];
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example/", apiKey = "k" }, Ct)).StatusCode);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);
        var signal = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.AsNoTracking().SingleAsync(s => s.UserId == erin && s.ExternalId.StartsWith("ticket:s1:"), Ct));
        var workId = signal.WorkItemId!.Value;

        // Re-triaged as spam, still Erin's and still OPEN: never work, so dropped, with no done block.
        _host.Twenty.Records["zendeskTickets"] = [TwentyTicketsTests.Ticket("s1", 5901, "m-erin", "Win a free cruise", triage: "SPAM", updatedAt: "2026-12-09T09:03:00.000Z")];
        factory.Clock.Set(start.AddMinutes(6));
        await sync.RunDueAsync(Ct);
        var (item, events, doneBlocks, after) = await _host.AsOrgAsync(async (_, db) => (
            await db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == workId, Ct),
            await db.PlanEvents.AsNoTracking().Where(e => e.WorkItemId == workId && (e.Kind == PlanEventKind.Completed || e.Kind == PlanEventKind.Dropped)).ToListAsync(Ct),
            await db.ScheduledBlocks.AsNoTracking().CountAsync(b => b.WorkItemId == workId && b.End > start.AddMinutes(6), Ct),
            await db.IncomingSignals.AsNoTracking().SingleAsync(s => s.Id == signal.Id, Ct)));
        Assert.Equal((WorkStatus.Dropped, null), (item.Status, item.CompletedAt));
        var dropped = Assert.Single(events);
        Assert.Equal((PlanEventKind.Dropped, "Spam in Twenty", Kept.Api.Intake.IntakeService.DroppedInSourceReason), (dropped.Kind, dropped.Reason, dropped.ReasonCode));
        Assert.Equal(0, doneBlocks);
        Assert.Equal((true, false), (after.ResolvedInSource, after.SuggestDone));
    }

    private async Task<List<IncomingSignal>> SignalsOfAsync(Guid userId) => await _host.AsOrgAsync(async (_, db) =>
        await db.IncomingSignals.AsNoTracking().Where(s => s.UserId == userId && s.ExternalId.StartsWith(TwentyTickets.IdPrefix)).ToListAsync(Ct));
}
