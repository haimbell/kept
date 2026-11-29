using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Intake;

/// <summary>
/// The default "Slack message waiting" policy: a DM or mention goes to the person it was sent to, never to the sender's
/// CRM account owner; a mention of several people gives each their own task; older policies from the template move over.
/// </summary>
public sealed class SlackPolicyTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IntakeHost _host = IntakeHost.For(factory);

    private Signal Slack(Guid userId, string id, SignalKind kind, string title) => new()
    {
        UserId = userId,
        Provider = SignalProviders.Slack,
        Kind = kind,
        ExternalId = id,
        ThreadId = id,
        Url = $"https://slack.example/{id}",
        Title = title,
        Snippet = title,
        // A client contact whose CRM account owner is Tom.
        Actor = new SignalActor("Rina", "rina@clientco.example"),
        Channel = "#shared-clientco",
        OccurredAt = factory.Clock.GetUtcNow().AddMinutes(-5),
    };

    /// <summary>Tom owns ClientCo in the CRM.</summary>
    private async Task<Guid> CrmOwnerAsync()
    {
        var (_, tom) = await _host.MemberAsync($"tom.{Guid.NewGuid():N}@example.com");
        await _host.AsOrgAsync(async (_, db) =>
        {
            var crm = new Connection { Provider = "twenty", Scope = ConnectionScope.Org, ConnectedById = tom, DisplayName = "CRM" };
            db.Connections.Add(crm);
            db.CrmRecords.Add(new CrmRecord { ConnectionId = crm.Id, Kind = CrmRecordKind.Company, ExternalId = $"co-{Guid.NewGuid():N}", Name = "ClientCo", Domain = "clientco.example", OwnerUserId = tom });
            return await Task.FromResult(0);
        });
        return tom;
    }

    private Task<Kept.Core.Planning.WorkItem> TaskOfAsync(SignalReceipt receipt) =>
        _host.AsOrgAsync(async (_, db) => await db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == receipt.WorkItemId, Ct));

    [Fact]
    public async Task The_default_slack_policy_assigns_to_the_person_messaged_not_the_crm_owner()
    {
        factory.NextMondayMorning();
        await factory.ManagerAsync();
        var policy = await _host.AsOrgAsync(async (_, db) => await db.ResponsePolicies.AsNoTracking().SingleAsync(p => p.TemplateKey == "slack-waiting" && p.Name == "Slack message waiting", Ct));
        Assert.Equal(AssignmentStrategy.Recipient, policy.Assignment);

        var tom = await CrmOwnerAsync();
        var maya = await _host.MemberAsync("maya.slackdm@example.com");

        var dm = await _host.EmitAsync(Slack(maya.Id, "dm:D1:1732.1", SignalKind.MessageAwaitingReply, "Rina: are we still on for Thursday?"));
        var task = await TaskOfAsync(dm);
        Assert.Equal(maya.Id, task.OwnerId);
        Assert.NotEqual(tom, task.OwnerId);
        Assert.NotNull(task.DeadlineAt);

        var mention = await _host.EmitAsync(Slack(maya.Id, "mention:C1:1732.2", SignalKind.Mention, "Rina: @maya can you check the invoice?"));
        Assert.Equal(maya.Id, (await TaskOfAsync(mention)).OwnerId);
    }

    [Fact]
    public async Task A_mention_of_several_people_gives_each_of_them_their_own_task()
    {
        factory.NextMondayMorning();
        await factory.ManagerAsync();
        await CrmOwnerAsync();
        var maya = await _host.MemberAsync("maya.slackmulti@example.com");
        var noa = await _host.MemberAsync("noa.slackmulti@example.com");

        // Each person's own Slack connection reports the same message to them.
        var forMaya = await _host.EmitAsync(Slack(maya.Id, "mention:C2:1732.3", SignalKind.Mention, "Rina: @maya @noa who can join the call?"));
        var forNoa = await _host.EmitAsync(Slack(noa.Id, "mention:C2:1732.3", SignalKind.Mention, "Rina: @maya @noa who can join the call?"));

        var (mine, hers) = (await TaskOfAsync(forMaya), await TaskOfAsync(forNoa));
        Assert.NotEqual(mine.Id, hers.Id);
        Assert.Equal((maya.Id, noa.Id), (mine.OwnerId, hers.OwnerId));
        Assert.NotEqual(forMaya.TriggerEventId, forNoa.TriggerEventId);

        // The same signal again for Maya is still one task.
        var again = await _host.EmitAsync(Slack(maya.Id, "mention:C2:1732.3", SignalKind.Mention, "Rina: @maya @noa who can join the call?"));
        Assert.Equal(mine.Id, again.WorkItemId);
    }

    [Fact]
    public async Task Policies_still_on_the_templates_old_assignment_move_to_the_recipient_and_edited_ones_stay()
    {
        await factory.ManagerAsync();
        // One an admin changed to round robin, beside the template's own.
        await _host.AsOrgAsync(async (_, db) =>
        {
            db.ResponsePolicies.Add(new ResponsePolicy { Name = "Slack, edited", TemplateKey = "slack-waiting", Status = PolicyStatus.Off, Source = TriggerSource.Slack, Assignment = AssignmentStrategy.RoundRobin, TargetMinutes = 120, DeadlineMinutes = 360 });
            return await Task.FromResult(0);
        });

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Back to before the fix: the template's policy is on the old CRM-owner assignment again. Then forward.
            var migrator = scope.ServiceProvider.GetRequiredService<KeptDbContext>().GetService<IMigrator>();
            // Later migrations roll back too, so this reads only the columns it needs, and always migrates forward again.
            await migrator.MigrateAsync("20261129093906_AiKeyStatus", cancellationToken: Ct);
            try
            {
                var before = await AssignmentsAsync();
                Assert.Equal(AssignmentStrategy.CrmOwner, before.Single(r => r.Key != "Slack, edited").Value);
            }
            finally
            {
                await migrator.MigrateAsync(cancellationToken: Ct);
            }
        }

        var rows = await AssignmentsAsync();
        Assert.Equal(AssignmentStrategy.RoundRobin, rows["Slack, edited"]);
        Assert.Equal(AssignmentStrategy.Recipient, rows.Single(r => r.Key != "Slack, edited").Value);
    }

    private Task<Dictionary<string, AssignmentStrategy>> AssignmentsAsync() => _host.AsOrgAsync(async (_, db) =>
        await db.ResponsePolicies.AsNoTracking().Where(p => p.TemplateKey == "slack-waiting").Select(p => new { p.Name, p.Assignment })
            .ToDictionaryAsync(p => p.Name, p => p.Assignment, Ct));
}
