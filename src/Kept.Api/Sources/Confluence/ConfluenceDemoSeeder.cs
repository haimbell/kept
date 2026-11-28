using Kept.Api.Demo;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.Confluence;

/// <summary>
/// seed-demo, Confluence part: Maya and Tom have connected Confluence (no tokens: the demo never calls Atlassian), and a
/// few realistic signals go through the real intake path: tasks assigned to them with due dates, a mention in a
/// comment, and a comment on Maya's own page she has since answered (Kept suggests done).
/// </summary>
public sealed class ConfluenceDemoSeeder(ISignalSink sink, TimeProvider clock) : IDemoSeeder
{
    private const string Site = "https://halden.atlassian.example/wiki";

    public int Order => 20;

    public async Task SeedAsync(DemoContext demo, CancellationToken ct)
    {
        var (maya, tom, dana, oren, noa) = (demo.People["maya"], demo.People["tom"], demo.People["dana"], demo.People["oren"], demo.People["noa"]);
        var now = clock.GetUtcNow();
        Connection Connect(Guid userId, string email) => new()
        {
            Provider = SignalProviders.Confluence,
            Scope = ConnectionScope.User,
            UserId = userId,
            ConnectedById = userId,
            DisplayName = $"halden.atlassian.example · {email}",
            ConnectedAt = now,
            LastSyncedAt = now,
        };

        var mayaConnection = Connect(maya.Id, maya.Email!);
        var tomConnection = Connect(tom.Id, tom.Email!);
        demo.Db.Connections.AddRange(mayaConnection, tomConnection);
        await demo.Db.SaveChangesAsync(ct);

        SignalActor Person(Kept.Infrastructure.Identity.KeptUser u) => new(u.DisplayName, u.Email, "demo-" + u.Id.ToString("N")[..8]);
        const string pricing = Site + "/spaces/SALES/pages/2291713/Q3+pricing+review";
        const string brightpath = Site + "/spaces/SALES/pages/2293761/Brightpath+renewal+plan";
        const string playbook = Site + "/spaces/PART/pages/2301954/Partner+onboarding+playbook";
        const string forecast = Site + "/spaces/SALES/pages/2297345/Seat+forecast+this+quarter";

        var signals = new List<Signal>
        {
            new()
            {
                UserId = maya.Id, ConnectionId = mayaConnection.Id, Provider = SignalProviders.Confluence, Kind = SignalKind.ActionItem,
                ExternalId = "task:demo-pricing-legal", ThreadId = "page:2291713", Url = pricing, Title = "Q3 pricing review",
                ActionTitle = "Send the updated pricing tiers to legal", Snippet = "Send the updated pricing tiers to legal for sign-off",
                Actor = Person(dana), Channel = "SALES space", OccurredAt = demo.At(0, "09:40"), DueAt = demo.At(2, "17:00"),
            },
            new()
            {
                UserId = maya.Id, ConnectionId = mayaConnection.Id, Provider = SignalProviders.Confluence, Kind = SignalKind.Mention,
                ExternalId = "comment:demo-brightpath-seats", ThreadId = "comment-thread:demo-brightpath-seats", Url = brightpath,
                Title = "Brightpath renewal plan", ActionTitle = $"Reply to {oren.DisplayName} · Brightpath renewal plan",
                Snippet = $"{oren.DisplayName} mentioned you: @{maya.DisplayName} can you confirm the seat count before Thursday's call? Finance needs it for the quote.",
                Actor = Person(oren), Channel = "SALES space", OccurredAt = demo.At(1, "11:15"),
            },
            new()
            {
                UserId = maya.Id, ConnectionId = mayaConnection.Id, Provider = SignalProviders.Confluence, Kind = SignalKind.Mention,
                ExternalId = "comment:demo-playbook-step3", ThreadId = "comment-thread:demo-playbook-step3", Url = playbook,
                Title = "Partner onboarding playbook", ActionTitle = $"Reply to {noa.DisplayName} · Partner onboarding playbook",
                Snippet = $"{noa.DisplayName} commented on your page: Step 3 still mentions the old portal; should partners use the new one?",
                Actor = Person(noa), Channel = "PART space", OccurredAt = demo.At(0, "14:05"),
            },
            new()
            {
                UserId = tom.Id, ConnectionId = tomConnection.Id, Provider = SignalProviders.Confluence, Kind = SignalKind.ActionItem,
                ExternalId = "task:demo-northwind-forecast", ThreadId = "page:2297345", Url = forecast, Title = "Seat forecast this quarter",
                ActionTitle = "Update the Northwind line after Pieter confirms the five extra seats",
                Snippet = "Update the Northwind line after Pieter confirms the five extra seats",
                Actor = Person(dana), Channel = "SALES space", OccurredAt = demo.At(1, "10:00"), DueAt = demo.At(4, "12:00"),
            },
        };

        foreach (var signal in signals)
        {
            await sink.UpsertAsync(signal, ct);
        }

        // Maya answered Noa in the comment thread: the next sync reports it resolved, and Kept suggests the task is done.
        var answered = signals[2];
        await sink.UpsertAsync(answered with { ResolvedInSource = true, ResolvedAt = demo.At(0, "15:20"), ResolvedBy = Person(maya) }, ct);
    }
}
