using Kept.Api.Demo;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// seed-demo, GitHub part: the GitHub App is installed on two Halden organisations, Maya and Tom have connected
/// GitHub (no tokens: the demo never calls GitHub), and a few signals go through the real intake path: an issue
/// assigned to Maya, a review requested of her, a mention in a PR comment, and a review she has since submitted
/// (Kept suggests done).
/// </summary>
public sealed class GitHubDemoSeeder(ISignalSink sink, TimeProvider clock) : IDemoSeeder
{
    public int Order => 40;

    public async Task SeedAsync(DemoContext demo, CancellationToken ct)
    {
        var db = demo.Db;
        var (maya, tom) = (demo.People["maya"], demo.People["tom"]);
        var now = clock.GetUtcNow();

        db.GitHubInstallations.AddRange(
            new GitHubInstallation
            {
                InstallationId = 51_000_001, AccountLogin = "halden", RepositorySelection = "selected", UpdatedAt = now,
                Repositories = ["halden/billing", "halden/pricing-api", "halden/portal", "halden/renewals"],
            },
            new GitHubInstallation
            {
                InstallationId = 51_000_002, AccountLogin = "halden-labs", RepositorySelection = "selected", UpdatedAt = now,
                Repositories = ["halden-labs/forecast", "halden-labs/seat-model"],
            });

        Connection Connect(Kept.Infrastructure.Identity.KeptUser person, long githubId, string login)
        {
            var c = new Connection
            {
                Provider = SignalProviders.GitHub,
                Scope = ConnectionScope.User,
                UserId = person.Id,
                ConnectedById = person.Id,
                DisplayName = $"{login} · {person.DisplayName}",
                ConnectedAt = now.AddDays(-2),
                LastSyncedAt = now.AddMinutes(-3),
            };
            db.Connections.Add(c);
            db.ExternalIdentities.Add(new ExternalIdentity { UserId = person.Id, Provider = SignalProviders.GitHub, ExternalUserId = githubId.ToString(System.Globalization.CultureInfo.InvariantCulture), Login = login, Confirmed = true });
            return c;
        }

        var mayaGitHub = Connect(maya, 81_000_101, "maya-halden");
        var tomGitHub = Connect(tom, 81_000_102, "tom-halden");
        await db.SaveChangesAsync(ct);

        var oren = new GitHubUser(81_000_105, "oren-halden", "Oren Shalev");
        var noa = new GitHubUser(81_000_104, "noa-halden", "Noa Peretz");
        var dana = new GitHubUser(81_000_103, "dana-halden", "Dana Levi");

        GitHubIssue Item(string repo, int number, string title, bool pr, DateTimeOffset at, GitHubUser author) =>
            new(repo, number, title, $"https://github.com/{repo}/{(pr ? "pull" : "issues")}/{number}", pr, false, null, at, at, null, author, [], [], null);

        var invoice = Item("halden/billing", 318, "Invoices show the old VAT number for Brightpath", false, demo.At(0, "08:50"), dana);
        var tiers = Item("halden/pricing-api", 142, "Add the partner tier to the pricing endpoint", true, demo.At(0, "10:20"), oren);
        var portal = Item("halden/portal", 77, "Renewal banner for accounts due this quarter", true, demo.At(0, "13:05"), noa);
        var seats = Item("halden-labs/seat-model", 23, "Seat model: handle mid-term upgrades", true, demo.At(1, "09:30"), oren);

        Signal For(Connection c, Guid user, Signal s) => s with { UserId = user, ConnectionId = c.Id };
        var signals = new List<Signal>
        {
            For(mayaGitHub, maya.Id, GitHubSignals.Assigned(invoice, dana, demo.At(0, "09:10"))),
            For(mayaGitHub, maya.Id, GitHubSignals.ReviewRequested(tiers, oren, demo.At(0, "10:25"))),
            For(mayaGitHub, maya.Id, GitHubSignals.Mention(portal, GitHubIds.CommentMention(portal.Thread, 2_000_771), noa,
                "@maya-halden does the banner copy match what we send in the renewal email? Want to ship it Wednesday.",
                portal.Url + "#issuecomment-2000771", demo.At(0, "14:40"))),
            For(tomGitHub, tom.Id, GitHubSignals.ReviewRequested(seats, oren, demo.At(1, "09:35"))),
        };

        foreach (var signal in signals)
        {
            await sink.UpsertAsync(signal, ct);
        }

        // Maya reviewed the pricing PR on GitHub: the review resolves the request, and Kept suggests the task is done.
        await sink.UpsertAsync(GitHubSignals.Resolved(signals[1], demo.At(0, "15:30"), GitHubSignals.Actor(new GitHubUser(81_000_101, "maya-halden", maya.DisplayName))), ct);
    }
}
