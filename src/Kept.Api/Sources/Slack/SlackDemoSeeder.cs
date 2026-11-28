using Kept.Api.Demo;
using Kept.Api.Intake;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.Slack;

/// <summary>
/// seed-demo, Slack part: Maya's and Tom's Slack connected (no token: the demo never calls Slack), and a few signals
/// through the real intake path so the Incoming feed has content: a DM waiting for a reply, a mention in #sales, a
/// group mention, a mention already answered (suggest done), and a reminder.
/// </summary>
public sealed class SlackDemoSeeder(IntakeService intake, TimeProvider clock) : IDemoSeeder
{
    public int Order => 30;

    public async Task SeedAsync(DemoContext demo, CancellationToken ct)
    {
        var db = demo.Db;
        var (maya, tom) = (demo.People["maya"], demo.People["tom"]);
        var now = clock.GetUtcNow();
        const string team = "https://halden.slack.com";

        Connection Connect(Kept.Infrastructure.Identity.KeptUser person, string handle)
        {
            var c = new Connection
            {
                Provider = SignalProviders.Slack,
                Scope = ConnectionScope.User,
                UserId = person.Id,
                ConnectedById = person.Id,
                DisplayName = $"{handle} · Halden Group",
                ConnectedAt = now.AddDays(-3),
                LastSyncedAt = now.AddMinutes(-4),
            };
            db.Connections.Add(c);
            db.ExternalIdentities.Add(new ExternalIdentity { UserId = person.Id, Provider = SignalProviders.Slack, ExternalUserId = $"THALDEN:U{handle.ToUpperInvariant()}", Login = "@" + handle, Confirmed = true });
            return c;
        }

        var mayaSlack = Connect(maya, "maya");
        var tomSlack = Connect(tom, "tom");
        await db.SaveChangesAsync(ct);

        static string Ts(DateTimeOffset at) => SlackTs.From(at);

        Signal Dm(Connection c, Guid user, string channel, DateTimeOffset at, string who, string handle, string text) => new()
        {
            UserId = user,
            ConnectionId = c.Id,
            Provider = SignalProviders.Slack,
            Kind = SignalKind.MessageAwaitingReply,
            ExternalId = $"dm:{channel}:{Ts(at)}",
            ThreadId = $"{channel}:{Ts(at)}",
            Url = SlackTs.Permalink(team, channel, Ts(at)),
            Title = $"DM from {who}",
            ActionTitle = $"Reply to {who}",
            Snippet = text,
            Actor = new SignalActor(who, Handle: "@" + handle),
            Channel = "@" + handle,
            OccurredAt = at,
            LastActivityAt = at,
        };

        Signal Mention(Connection c, Guid user, string channelId, string channel, DateTimeOffset at, string who, string handle, string text, bool group = false) => new()
        {
            UserId = user,
            ConnectionId = c.Id,
            Provider = SignalProviders.Slack,
            Kind = SignalKind.Mention,
            ExternalId = $"mention:{channelId}:{Ts(at)}",
            ThreadId = $"{channelId}:{Ts(at)}",
            Url = SlackTs.Permalink(team, channelId, Ts(at)),
            Title = $"{(group ? "Group mention" : "Mention")} by {who} in #{channel}",
            ActionTitle = $"Reply to {who} in #{channel}",
            Snippet = text,
            Actor = new SignalActor(who, Handle: "@" + handle),
            Channel = "#" + channel,
            OccurredAt = at,
            LastActivityAt = at,
        };

        intake.Replan = false;
        var signals = new List<Signal>
        {
            Dm(mayaSlack, maya.Id, "D0MAYADANA", now.AddMinutes(-35), "Dana Levi", "dana",
                "Can you send me the Brightpath renewal numbers before my 3pm with their CFO?"),
            Mention(mayaSlack, maya.Id, "C0SALES001", "sales", now.AddMinutes(-80), "Tom Weiss", "tom",
                "@maya do we still have the updated pricing deck for Northwind? They asked for it on the call."),
            Mention(mayaSlack, maya.Id, "C0DEALS002", "deals-desk", now.AddHours(-3), "Oren Bar", "oren",
                "@account-owners please update close dates on your Q4 opportunities by Thursday.", group: true),
            Mention(mayaSlack, maya.Id, "C0SALES001", "sales", now.AddHours(-26), "Noa Peretz", "noa",
                "@maya which template did you use for the Halden & Co proposal?") with
            {
                // Maya answered in the thread this morning: done in Slack, Kept suggests done.
                ResolvedInSource = true,
                ResolvedAt = now.AddHours(-2),
            },
            new()
            {
                UserId = maya.Id,
                ConnectionId = mayaSlack.Id,
                Provider = SignalProviders.Slack,
                Kind = SignalKind.ActionItem,
                ExternalId = "reminder:Rm0DEMO001",
                ThreadId = "reminder:Rm0DEMO001",
                Title = "Reminder: follow up with Adèle on the signed renewal",
                ActionTitle = "Follow up with Adèle on the signed renewal",
                Snippet = "follow up with Adèle on the signed renewal",
                Channel = "Slack reminders",
                OccurredAt = now.AddHours(-20),
                DueAt = demo.At(4, "10:00"),
            },
            Dm(tomSlack, tom.Id, "D0TOMSAM01", now.AddMinutes(-50), "Sam Ortiz", "sam",
                "Did the Northwind contract go out? Legal is asking."),
        };

        foreach (var s in signals.Where(s => !s.ResolvedInSource))
        {
            await intake.UpsertAsync(s, ct);
        }

        // The answered one: first seen open yesterday, then resolved, as a real sync would.
        var answered = signals.Single(s => s.ResolvedInSource);
        await intake.UpsertAsync(answered with { ResolvedInSource = false, ResolvedAt = null }, ct);
        await intake.UpsertAsync(answered, ct);
        intake.Replan = true;
    }
}
