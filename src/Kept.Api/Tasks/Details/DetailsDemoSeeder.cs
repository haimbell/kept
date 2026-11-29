using Kept.Api.Demo;
using Kept.Api.Sources;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tasks.Details;

/// <summary>
/// seed-demo, task details part: the CRM Halden reads its clients from (Twenty, connected without a key: the demo never
/// calls it), the clients and contacts in it, the thread behind Lina's email, a check-in task linked to its client's
/// record, and notes and links on some recurring work and constants (others stay empty, to show that state). The
/// demo's connections have no tokens, so every "What" shows the line Kept keeps rather than a live read.
/// </summary>
public sealed class DetailsDemoSeeder(TimeProvider clock) : IDemoSeeder
{
    public int Order => 60;

    /// <summary>Where the demo CRM lives. ".example" never resolves: links show, nothing is called.</summary>
    public const string CrmBase = "https://crm.halden.example";

    public async Task SeedAsync(DemoContext demo, CancellationToken ct)
    {
        var db = demo.Db;
        var (maya, tom, dana) = (demo.People["maya"], demo.People["tom"], demo.People["dana"]);
        var now = clock.GetUtcNow();

        var crm = new Connection
        {
            OrgId = demo.Org.Id, Provider = Providers.Twenty, Scope = ConnectionScope.Org, ConnectedById = dana.Id,
            DisplayName = "Twenty CRM", ConnectedAt = now.AddDays(-30), LastSyncedAt = now.AddMinutes(-12),
        };
        db.Connections.Add(crm);

        CrmRecord Company(string id, string name, string domain, string tier, Guid owner) => new()
        {
            OrgId = demo.Org.Id, ConnectionId = crm.Id, Kind = CrmRecordKind.Company, ExternalId = id, Name = name, Domain = domain, Tier = tier, OwnerUserId = owner, SyncedAt = now,
        };

        CrmRecord Person(string id, string name, string email, string company, Guid owner) => new()
        {
            OrgId = demo.Org.Id, ConnectionId = crm.Id, Kind = CrmRecordKind.Person, ExternalId = id, Name = name, Emails = [email], CompanyExternalId = company, OwnerUserId = owner, SyncedAt = now,
        };

        const string brightpath = "6f1c2a10-0000-4000-8000-000000000001";
        const string lumen = "6f1c2a10-0000-4000-8000-000000000002";
        const string northwind = "6f1c2a10-0000-4000-8000-000000000003";
        db.CrmRecords.AddRange(
            Company(brightpath, "Brightpath", "brightpath.example", "Key account", maya.Id),
            Company(lumen, "Lumen Labs", "lumenlabs.example", "Standard", maya.Id),
            Company(northwind, "Northwind", "northwind.example", "Standard", tom.Id),
            Person("6f1c2a10-0000-4000-8000-000000000011", "Lina Park", "lina.park@brightpath.example", brightpath, maya.Id),
            Person("6f1c2a10-0000-4000-8000-000000000012", "Adèle Martin", "adele.martin@brightpath.example", brightpath, maya.Id),
            Person("6f1c2a10-0000-4000-8000-000000000013", "Ravi Shah", "ravi@lumenlabs.example", lumen, maya.Id),
            Person("6f1c2a10-0000-4000-8000-000000000014", "Pieter de Vries", "pieter@northwind.example", northwind, tom.Id));

        // The thread behind Lina's email, in Maya's mailbox: who sent it, so the panel names her and her company.
        var gmail = await db.Connections.FirstAsync(c => c.UserId == maya.Id && c.Provider == SignalProviders.Gmail, ct);
        var lina = await db.TriggerEvents.SingleAsync(t => t.ExternalId == "demo-thread-brightpath-pricing", ct);
        lina.Url ??= "https://mail.google.com/mail/u/0/#inbox/demo-brightpath-pricing";
        db.TriggerThreads.Add(new TriggerThread
        {
            OrgId = demo.Org.Id, TriggerEventId = lina.Id, ConnectionId = gmail.Id, UserId = maya.Id, ThreadId = "demo-brightpath-pricing",
            SenderEmail = "lina.park@brightpath.example", SenderName = "Lina Park", Subject = "Question about the new pricing tiers", LastInboundAt = lina.OccurredAt,
        });

        // A check-in that names its client and links to the record, instead of a "client check-ins" box.
        var record = new ExternalItem
        {
            OrgId = demo.Org.Id, ConnectionId = crm.Id, Provider = Providers.Twenty, ExternalId = lumen, Title = "Lumen Labs",
            Url = $"{CrmBase}/object/company/{lumen}", SyncedAt = now,
        };
        db.ExternalItems.Add(record);
        var checkIn = new WorkItem
        {
            OrgId = demo.Org.Id, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Check in with Ravi · Lumen Labs",
            Notes = "They signed up for the team plan on Thursday. Ask how the first week went and whether they need a second onboarding call.",
            EffortSeconds = 20 * 60, MinBlockMinutes = 20, Rank = 55, Horizon = Horizon.ThisWeek, ExternalItemId = record.Id,
            ContextId = demo.Contexts["calls"].Id, Tags = ["check-in"],
        };
        db.WorkItems.Add(checkIn);
        db.PlanEvents.Add(new PlanEvent { OrgId = demo.Org.Id, WorkItemId = checkIn.Id, ActorId = maya.Id, UserId = maya.Id, Kind = PlanEventKind.Created, At = now.AddHours(-3) });

        // Notes and links: what the recurring work and some constants are for. Tom's "Pipeline hygiene" and Maya's
        // morning walk stay empty, to show the "no details yet" state.
        var checkIns = await db.RecurringWork.SingleAsync(r => r.OwnerId == maya.Id && r.Title == "Weekly client check-ins", ct);
        checkIns.Note = "Calls with the key accounts renewing this quarter: Brightpath, Halden & Co and Lumen Labs.";
        checkIns.Link = $"{CrmBase}/objects/companies?view=renewing-this-quarter";
        var lunch = await db.Constants.SingleAsync(c => c.OwnerId == maya.Id && c.Name == "Lunch", ct);
        lunch.Note = "Away from the desk; phone on silent.";
        var planning = await db.Constants.SingleAsync(c => c.TeamId == demo.Sales.Id && c.Name == "Weekly planning", ct);
        planning.Note = "Each of us brings the week's top three and anything blocked.";
        planning.Link = "https://docs.halden.example/sales/weekly-planning";
        await db.SaveChangesAsync(ct);
    }
}
