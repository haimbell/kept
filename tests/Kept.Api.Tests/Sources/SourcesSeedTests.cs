using Kept.Api.Demo;
using Kept.Core.Organisations;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>seed-demo's sources part: tiers, webhook keys, Adèle answered in time and a waiting client email.</summary>
public sealed class SourcesSeedTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seeds_policies_tiers_and_a_client_email_trigger()
    {
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await DemoSeed.RunAsync(scope.ServiceProvider, TextWriter.Null, Ct));
        }

        await using var check = factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<KeptDbContext>();
        using var _ = check.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(await db.Organisations.Select(o => o.Id).SingleAsync(Ct));

        var signup = await db.ResponsePolicies.SingleAsync(p => p.Source == TriggerSource.Webhook, Ct);
        Assert.Equal("new-signup-outreach", signup.Key);
        Assert.NotNull(signup.WebhookSecretCiphertext);
        Assert.Contains(await db.ClientTierRules.Select(r => r.Pattern).ToListAsync(Ct), p => p == "northwind.example");

        var adele = await db.TriggerEvents.SingleAsync(e => e.Summary!.StartsWith("Adèle"), Ct);
        Assert.Equal(35 * 60, adele.ResponseSeconds);

        var northwind = await db.TriggerEvents.SingleAsync(e => e.ExternalId == "<demo-northwind-seats@northwind.example>", Ct);
        Assert.Equal("Standard", northwind.ClientTier);
        Assert.Equal("Client email · standard", (await db.ResponsePolicies.SingleAsync(p => p.Id == northwind.PolicyId, Ct)).Name);
        var task = await db.WorkItems.SingleAsync(w => w.TriggerEventId == northwind.Id, Ct);
        Assert.Equal("Reply to Pieter · Northwind", task.Title);
        Assert.NotNull(task.DeadlineAt);
    }
}
