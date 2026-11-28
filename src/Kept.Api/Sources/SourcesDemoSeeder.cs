using Kept.Api.Demo;
using Kept.Api.Sources.Policies;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

/// <summary>
/// seed-demo, sources part: more client tiers, webhook keys and secrets on the seeded policies, Adèle's email answered
/// within its target (last week, for the stats), and a waiting Northwind email raised through the real trigger path.
/// </summary>
public sealed class SourcesDemoSeeder(TriggerService triggers, ISecretProtector protector) : IDemoSeeder
{
    public int Order => 10;

    public async Task SeedAsync(DemoContext demo, CancellationToken ct)
    {
        var db = demo.Db;
        var (maya, tom, dana) = (demo.People["maya"], demo.People["tom"], demo.People["dana"]);

        db.ClientTierRules.AddRange(
            new ClientTierRule { Pattern = "northwind.example", Tier = "Standard" },
            new ClientTierRule { Pattern = "adele.martin@brightpath.example", Tier = "Key account" });

        var policies = await db.ResponsePolicies.ToListAsync(ct);
        foreach (var policy in policies)
        {
            policy.Key ??= PolicyMatch.Slug(policy.Name);
            if (policy.Source == TriggerSource.Webhook)
            {
                // A fresh secret nobody knows yet: the admin rotates it on the Policies screen to see one.
                policy.WebhookSecretCiphertext ??= protector.Protect(PoliciesModule.NewSecret());
                policy.EligibleUserIds = [demo.People["noa"].Id, demo.People["sam"].Id];
            }

            if (policy.Name.StartsWith("Client email", StringComparison.Ordinal))
            {
                policy.Escalation = [new() { AtPercent = 75, Notify = EscalationAudience.OwnerAndManager }];
            }
        }

        policies.Single(p => p.Source == TriggerSource.SharedInbox).SenderFilters = ["support-partners.example"];
        var keyAccounts = policies.Single(p => p.ClientTier == "Key account");
        keyAccounts.BackupUserId = dana.Id;
        await db.SaveChangesAsync(ct);

        // Adèle (Brightpath, key account) wrote on last Tuesday at 10:05; Maya replied at 10:40, inside the hour.
        var adele = new TriggerEvent
        {
            PolicyId = keyAccounts.Id,
            Source = TriggerSource.Mailbox,
            ExternalId = "<demo-adele-renewal@brightpath.example>",
            OccurredAt = demo.At(-6, "10:05"),
            DetectedAt = demo.At(-6, "10:06"),
            Summary = "Adèle Martin (Brightpath) · Renewal paperwork",
            ClientTier = "Key account",
            ResolvedAt = demo.At(-6, "10:40"),
            ResponseSeconds = 35 * 60,
        };
        db.TriggerEvents.Add(adele);
        db.WorkItems.Add(new WorkItem
        {
            OwnerId = maya.Id,
            CreatedById = maya.Id,
            Title = "Reply to Adèle · Brightpath",
            TimeClass = TimeClass.DeadlineBound,
            HintEffortSeconds = 1200,
            MinBlockMinutes = 20,
            TargetAt = demo.At(-6, "11:05"),
            DeadlineAt = demo.At(-6, "14:05"),
            TriggerEventId = adele.Id,
            Tags = ["client email"],
            Status = WorkStatus.Done,
            CompletedAt = demo.At(-6, "10:40"),
            ContextId = demo.Contexts["email"].Id,
        });
        await db.SaveChangesAsync(ct);

        // A standard-tier client email waiting for Tom: assigned, timed and alerted by the same path a mailbox sync uses.
        await triggers.RaiseAsync(new TriggerInput
        {
            Source = TriggerSource.Mailbox,
            ExternalId = "<demo-northwind-seats@northwind.example>",
            OccurredAt = demo.At(3, "10:20"),
            Title = "Reply to Pieter · Northwind",
            Summary = "Pieter de Vries (Northwind) · Adding five seats before renewal",
            SenderEmail = "pieter@northwind.example",
            RecipientUserId = tom.Id,
            Tag = "client email",
        }, replan: false, ct);
    }
}
