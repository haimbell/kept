using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Policies;
using Kept.Core.Integrations;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>Twenty CRM, org-level and read-only: its tier field overrides the domain rules and its account owner gets the work.</summary>
public sealed class TwentyTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task The_crm_tier_overrides_the_domain_rule_and_the_account_owner_gets_the_email()
    {
        factory.Clock.Set(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        var admin = await _host.AdminAsync();
        var maya = await _host.MemberAsync("maya.crm@example.com");
        var tom = await _host.MemberAsync("tom.crm@example.com");

        await _host.AsOrgAsync((_, db) =>
        {
            // The rule says Standard; the CRM says Key account. The CRM wins.
            db.ClientTierRules.Add(new ClientTierRule { Pattern = "brightpath.example", Tier = "Standard" });
            db.ResponsePolicies.AddRange(
                new ResponsePolicy { Name = "Key accounts", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, ClientTier = "Key account", Assignment = AssignmentStrategy.CrmOwner, TargetMinutes = 60, DeadlineMinutes = 240 },
                new ResponsePolicy { Name = "Standard", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, Assignment = AssignmentStrategy.CrmOwner, TargetMinutes = 240, DeadlineMinutes = 1440 });
            return Task.CompletedTask;
        });

        _host.Twenty.Records["companies"] =
        [
            """{"id":"c1","name":"Brightpath","domainName":{"primaryLinkUrl":"https://www.brightpath.example"},"accountOwnerId":"m-tom","tier":"KEY"}""",
            """{"id":"c2","name":"Northwind","domainName":{"primaryLinkUrl":"northwind.example"},"accountOwnerId":null,"tier":"SMALL"}""",
        ];
        _host.Twenty.Records["people"] =
        [
            """{"id":"p1","name":{"firstName":"Adèle","lastName":"Martin"},"emails":{"primaryEmail":"Adele@Brightpath.example","additionalEmails":[]},"companyId":"c1"}""",
        ];
        _host.Twenty.Records["workspaceMembers"] = ["""{"id":"m-tom","userEmail":"tom.crm@example.com"}"""];

        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", apiKey = "k", tierField = "tier" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "not a url", apiKey = "k", tierField = "tier" }, Ct)).StatusCode);
        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new
        {
            baseUrl = "https://crm.halden.example/",
            apiKey = "twenty-secret-key",
            tierField = "tier",
            tierMap = new Dictionary<string, string> { ["KEY"] = "Key account" },
        }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/connections/{connectionId}/sync", null, Ct)).StatusCode);
        Assert.All(_host.Twenty.ApiKeysUsed, k => Assert.Equal("twenty-secret-key", k));

        // The key never comes back, not even to the admin; members see only that the CRM is connected.
        var asAdmin = await admin.GetStringAsync("/api/connections", Ct);
        Assert.DoesNotContain("twenty-secret-key", asAdmin);
        Assert.Contains("crm.halden.example", asAdmin);
        Assert.DoesNotContain("crm.halden.example", await maya.Client.GetStringAsync("/api/connections", Ct));

        var tiers = await admin.GetFromJsonAsync<JsonElement>("/api/client-tiers", Ct);
        Assert.Equal((true, "tier", 2, 1), (tiers.GetProperty("crm").GetProperty("connected").GetBoolean(), tiers.GetProperty("crm").GetProperty("tierField").GetString(),
            tiers.GetProperty("crm").GetProperty("companies").GetInt32(), tiers.GetProperty("crm").GetProperty("people").GetInt32()));

        var outcome = await _host.AsOrgAsync(async (sp, db) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            Assert.Equal("Key account", resolver.Resolve("adele@brightpath.example").Tier);
            Assert.Equal("Key account", resolver.Resolve("someone.else@brightpath.example").Tier);
            // An unmapped CRM value falls back to the rules (none for Northwind): a known client without a tier.
            Assert.Equal((true, (string?)null), (resolver.Resolve("pieter@northwind.example").IsClient, resolver.Resolve("pieter@northwind.example").Tier));
            Assert.False(resolver.Resolve("tom.crm@example.com").IsClient);

            return await sp.GetRequiredService<TriggerService>().RaiseAsync(new TriggerInput
            {
                Source = TriggerSource.Mailbox,
                ExternalId = "<crm-1@brightpath.example>",
                OccurredAt = new DateTimeOffset(2026, 12, 3, 8, 45, 0, TimeSpan.Zero),
                Title = "Reply to Adèle · Brightpath",
                Summary = "Adèle Martin (Brightpath) · Pricing",
                SenderEmail = "adele@brightpath.example",
                RecipientUserId = maya.Id,
            }, ct: Ct);
        });

        Assert.NotNull(outcome);
        var policy = await _host.AsOrgAsync(async (_, db) => await db.ResponsePolicies.SingleAsync(p => p.Id == outcome.Trigger.PolicyId, Ct));
        Assert.Equal("Key accounts", policy.Name);
        Assert.Equal("Key account", outcome.Trigger.ClientTier);
        // Tom owns Brightpath in the CRM, so it's his, though it landed in Maya's mailbox.
        Assert.Equal(tom.Id, outcome.Task!.OwnerId);
        Assert.Equal(tom.Id, await _host.AsOrgAsync(async (_, db) => (await db.CrmRecords.SingleAsync(r => r.ExternalId == "c1", Ct)).OwnerUserId));

        // Disconnecting removes what was read from the CRM.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/connections/{connectionId}", Ct)).StatusCode);
        Assert.Equal(0, await _host.AsOrgAsync(async (_, db) => await db.CrmRecords.CountAsync(Ct)));
    }
}
