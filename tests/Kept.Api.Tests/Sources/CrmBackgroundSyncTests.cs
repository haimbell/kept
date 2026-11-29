using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Policies;
using Kept.Api.Sources.Sync;
using Kept.Core.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// The CRM's clients reach Kept by themselves: connecting schedules a sync the runner picks up, it repeats on the CRM
/// interval, and the tier field is detected when the admin names none. Nobody has to press "fetch".
/// </summary>
public sealed class CrmBackgroundSyncTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task Connecting_the_crm_syncs_clients_in_the_background_and_again_on_the_interval_with_the_tier_field_detected()
    {
        var start = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        factory.Clock.Set(start);
        var admin = await _host.AdminAsync();
        _host.Twenty.Records["companies"] =
        [
            """{"id":"c1","name":"Brightpath","domainName":{"primaryLinkUrl":"brightpath.example"},"accountOwnerId":null,"clientTier":"Key"}""",
            """{"id":"c2","name":"Northwind","domainName":{"primaryLinkUrl":"northwind.example"},"accountOwnerId":null,"clientTier":null}""",
        ];
        _host.Twenty.Records["people"] = [];
        _host.Twenty.Records["workspaceMembers"] = [];

        // No tier field named: Kept will look for one.
        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", apiKey = "k" }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();

        // Connected, not synced yet: the list says so rather than asking anyone to fetch.
        var before = (await admin.GetFromJsonAsync<JsonElement>("/api/clients", Ct)).GetProperty("crm");
        Assert.True(before.GetProperty("connected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("lastSyncedAt").ValueKind);

        // The runner's pass picks the new connection up.
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        await sync.RunDueAsync(Ct);
        var crm = (await admin.GetFromJsonAsync<JsonElement>("/api/clients", Ct)).GetProperty("crm");
        Assert.Equal((2, "clientTier", true), (crm.GetProperty("companies").GetInt32(), crm.GetProperty("tierField").GetString(), crm.GetProperty("tierFieldDetected").GetBoolean()));
        Assert.Equal(start, crm.GetProperty("lastSyncedAt").GetDateTimeOffset());
        var connection = await admin.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        var twenty = connection.GetProperty("org").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == connectionId).GetProperty("twenty");
        Assert.Equal((JsonValueKind.Null, "clientTier"), (twenty.GetProperty("tierField").ValueKind, twenty.GetProperty("detectedTierField").GetString()));

        await _host.AsOrgAsync(async (sp, _) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            Assert.Equal("Key", resolver.Resolve("ana@brightpath.example").Tier);
        });

        // Tasks are on, so the next run is on the mail interval (5 minutes) for tasks; clients wait for the CRM one (30).
        var next = await _host.AsOrgAsync(async (_, db) => await db.JobLeases.Where(j => j.Key == JobLease.SyncKey(connectionId)).Select(j => j.NextRunAt).SingleAsync(Ct));
        Assert.Equal(start.AddMinutes(5), next);

        // A company added in the CRM arrives on the next pass once it is due, and not before.
        _host.Twenty.Records["companies"].Add("""{"id":"c3","name":"Lumen Labs","domainName":{"primaryLinkUrl":"lumen.example"},"accountOwnerId":null}""");
        factory.Clock.Set(start.AddMinutes(10));
        await sync.RunDueAsync(Ct);
        Assert.Equal(2, await CompaniesAsync());
        factory.Clock.Set(start.AddMinutes(31));
        await sync.RunDueAsync(Ct);
        Assert.Equal(3, await CompaniesAsync());

        // An admin naming a field overrides the detection, and the change syncs straight away.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", tierField = "segment" }, Ct)).StatusCode);
        await sync.RunDueAsync(Ct);
        crm = (await admin.GetFromJsonAsync<JsonElement>("/api/clients", Ct)).GetProperty("crm");
        Assert.Equal(("segment", false), (crm.GetProperty("tierField").GetString(), crm.GetProperty("tierFieldDetected").GetBoolean()));
    }

    private Task<int> CompaniesAsync() => _host.AsOrgAsync(async (_, db) => await db.CrmRecords.CountAsync(r => r.Kind == CrmRecordKind.Company, Ct));
}

/// <summary>A CRM with no tier field: clients still come through, all counting the same, and a pick in Kept marks the key ones.</summary>
public sealed class CrmWithoutTierFieldTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task Without_a_tier_field_clients_are_untiered_until_marked_in_kept()
    {
        factory.Clock.Set(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));
        var admin = await _host.AdminAsync();
        _host.Twenty.Records["companies"] =
        [
            """{"id":"c1","name":"Brightpath","domainName":{"primaryLinkUrl":"brightpath.example"},"accountOwnerId":null,"employees":40,"idealCustomerProfile":false}""",
            """{"id":"c2","name":"Northwind","domainName":{"primaryLinkUrl":"northwind.example"},"accountOwnerId":null,"employees":12}""",
        ];
        _host.Twenty.Records["people"] =
            ["""{"id":"p1","name":{"firstName":"Ana","lastName":"Ruiz"},"emails":{"primaryEmail":"ana@brightpath.example","additionalEmails":[]},"companyId":"c1","jobTitle":"CTO"}"""];
        _host.Twenty.Records["workspaceMembers"] = [];

        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = "https://crm.example", apiKey = "k", tierField = "  " }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await _host.App.Services.GetRequiredService<SyncService>().RunDueAsync(Ct);

        var page = await admin.GetFromJsonAsync<JsonElement>("/api/clients", Ct);
        var crm = page.GetProperty("crm");
        Assert.Equal((2, JsonValueKind.Null, false, JsonValueKind.Null),
            (crm.GetProperty("companies").GetInt32(), crm.GetProperty("tierField").ValueKind, crm.GetProperty("tierFieldDetected").GetBoolean(), crm.GetProperty("lastError").ValueKind));
        Assert.Equal(2, page.GetProperty("untiered").GetInt32());

        await _host.AsOrgAsync(async (sp, _) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            // Both are clients, neither has a tier: they count the same.
            Assert.Equal((true, (string?)null), (resolver.Resolve("ana@brightpath.example").IsClient, resolver.Resolve("ana@brightpath.example").Tier));
            Assert.Equal((true, (string?)null), (resolver.Resolve("bo@northwind.example").IsClient, resolver.Resolve("bo@northwind.example").Tier));
        });

        // Marking one as Key in Kept is all it takes.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/clients/c1/tier", new { tier = "Key" }, Ct)).StatusCode);
        await _host.AsOrgAsync(async (sp, _) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            Assert.Equal("Key", resolver.Resolve("ana@brightpath.example").Tier);
            Assert.Null(resolver.Resolve("bo@northwind.example").Tier);
        });
    }
}

/// <summary>Which Twenty field looks like the tier: a known name first, then any field with "tier" in it; only fields with a value count.</summary>
public sealed class TwentyTierFieldDetectionTests
{
    private static List<JsonElement> Records(params string[] json) => [.. json.Select(j => JsonDocument.Parse(j).RootElement.Clone())];

    [Theory]
    [InlineData("""{"id":"c1","plan":"Pro","AccountTier":"Gold"}""", "", "AccountTier")]
    [InlineData("""{"id":"c1","partnerTierLevel":"2"}""", "", "partnerTierLevel")]
    [InlineData("""{"id":"c1","tier":null,"name":"x"}""", """{"id":"p1","tier":"KEY"}""", "tier")]
    [InlineData("""{"id":"c1","segment":["Enterprise"]}""", "", "segment")]
    [InlineData("""{"id":"c1","tier":"","employees":5}""", """{"id":"p1","jobTitle":"CTO"}""", null)]
    public void Detects_the_likely_tier_field(string company, string person, string? expected) =>
        Assert.Equal(expected, Kept.Api.Sources.Twenty.TwentyConnector.DetectTierField(Records(company), person.Length == 0 ? [] : Records(person)));
}
