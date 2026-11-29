using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Clients;
using Kept.Api.Sources.Policies;
using Kept.Core.Organisations;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Settings → Clients: the CRM's companies with their tier and its source, a pick per company (or many at once) kept
/// in Kept, the tier list, and the suggestion. A pick in Kept beats the CRM's field, which beats the domain rules.
/// </summary>
public sealed class ClientsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task Admins_list_the_crm_clients_pick_tiers_one_or_many_and_the_pick_wins()
    {
        factory.Clock.Set(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        var admin = await _host.AdminAsync();
        var maya = await _host.MemberAsync("maya.clients@example.com");
        var tom = await _host.MemberAsync("tom.clients@example.com");

        await _host.AsOrgAsync((_, db) =>
        {
            db.ClientTierRules.Add(new ClientTierRule { Pattern = "brightpath.example", Tier = "Other" });
            db.ClientTierRules.Add(new ClientTierRule { Pattern = "northwind.example", Tier = "Standard" });
            return Task.CompletedTask;
        });

        // Brightpath: CRM says Key. Northwind: no CRM value, a rule says Standard. Lumen and 27 more: nothing.
        _host.Twenty.Records["companies"] =
        [
            """{"id":"c-bright","name":"Brightpath","domainName":{"primaryLinkUrl":"https://www.brightpath.example"},"accountOwnerId":"m-tom","tier":"KEY"}""",
            """{"id":"c-north","name":"Northwind","domainName":{"primaryLinkUrl":"northwind.example"},"accountOwnerId":null,"tier":null}""",
            """{"id":"c-lumen","name":"Lumen Labs","domainName":{"primaryLinkUrl":"lumen.example"},"accountOwnerId":null,"tier":null}""",
            .. Enumerable.Range(1, 27).Select(i => $$"""{"id":"c-{{i:00}}","name":"Acme {{i:00}}","domainName":{"primaryLinkUrl":"acme{{i:00}}.example"},"accountOwnerId":null,"tier":null}"""),
        ];
        _host.Twenty.Records["people"] =
        [
            """{"id":"p1","name":{"firstName":"Adèle","lastName":"Martin"},"emails":{"primaryEmail":"adele@brightpath.example","additionalEmails":[]},"companyId":"c-bright"}""",
            """{"id":"p2","name":{"firstName":"Lia","lastName":"Chen"},"emails":{"primaryEmail":"lia@lumen.example","additionalEmails":["lia@lumen-eu.example"]},"companyId":"c-lumen"}""",
            """{"id":"p3","name":{"firstName":"Bo","lastName":"Lund"},"emails":{"primaryEmail":"bo@lumen.example","additionalEmails":[]},"companyId":"c-lumen"}""",
        ];
        _host.Twenty.Records["workspaceMembers"] = ["""{"id":"m-tom","userEmail":"tom.clients@example.com"}"""];
        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new
        {
            baseUrl = "https://crm.example",
            apiKey = "k",
            tierField = "tier",
            tierMap = new Dictionary<string, string> { ["KEY"] = "Key" },
        }, Ct);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();

        // Refresh from CRM runs the sync; members can't.
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PostAsync("/api/clients/refresh", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/clients/refresh", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.GetAsync("/api/clients", Ct)).StatusCode);

        // A thread from Lumen in the last 90 days.
        await _host.AsOrgAsync((_, db) =>
        {
            var trigger = new TriggerEvent { Source = TriggerSource.Mailbox, ExternalId = "<lumen-1@lumen.example>", OccurredAt = factory.Clock.GetUtcNow().AddDays(-3) };
            db.TriggerEvents.Add(trigger);
            db.TriggerThreads.Add(new TriggerThread { TriggerEventId = trigger.Id, ConnectionId = connectionId, ThreadId = "th-1", SenderEmail = "bo@lumen.example", LastInboundAt = factory.Clock.GetUtcNow().AddDays(-3) });
            return Task.CompletedTask;
        });

        // First page, 25 by name; the total and the per-tier counts cover everything.
        var first = await admin.GetFromJsonAsync<JsonElement>("/api/clients", Ct);
        Assert.True(first.GetProperty("crm").GetProperty("connected").GetBoolean());
        Assert.Equal((30, 1, 25, 25), (first.GetProperty("total").GetInt32(), first.GetProperty("page").GetInt32(), first.GetProperty("pageSize").GetInt32(), first.GetProperty("items").GetArrayLength()));
        Assert.Equal(28, first.GetProperty("untiered").GetInt32());
        Assert.Equal(5, (await admin.GetFromJsonAsync<JsonElement>("/api/clients?page=2", Ct)).GetProperty("items").GetArrayLength());

        var bright = Row(await admin.GetFromJsonAsync<JsonElement>("/api/clients?search=bright", Ct), "c-bright");
        Assert.Equal(("Key", "crm", "Other", "tom.clients@example.com", 1), (bright.GetProperty("tier").GetString(), bright.GetProperty("source").GetString(),
            bright.GetProperty("ruleTier").GetString(), bright.GetProperty("ownerName").GetString(), bright.GetProperty("contacts").GetInt32()));
        var lumenPage = await admin.GetFromJsonAsync<JsonElement>("/api/clients?search=lumen-eu", Ct);
        var lumen = Row(lumenPage, "c-lumen");
        Assert.Equal(1, lumenPage.GetProperty("total").GetInt32());
        Assert.Equal(["lumen.example", "lumen-eu.example"], lumen.GetProperty("domains").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal((2, 1, "none"), (lumen.GetProperty("contacts").GetInt32(), lumen.GetProperty("threads").GetInt32(), lumen.GetProperty("source").GetString()));
        Assert.Equal("rule", Row(await admin.GetFromJsonAsync<JsonElement>("/api/clients?tier=standard", Ct), "c-north").GetProperty("source").GetString());
        Assert.Equal(28, (await admin.GetFromJsonAsync<JsonElement>("/api/clients?tier=none&pageSize=100", Ct)).GetProperty("items").GetArrayLength());
        // The exceptions: every client with a tier, from any source.
        var tiered = await admin.GetFromJsonAsync<JsonElement>("/api/clients?tier=any&pageSize=100", Ct);
        Assert.Equal(["Brightpath", "Northwind"], tiered.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        var untieredFirst = await admin.GetFromJsonAsync<JsonElement>("/api/clients?untieredFirst=true&pageSize=100", Ct);
        Assert.Equal(["Brightpath", "Northwind"], untieredFirst.GetProperty("items").EnumerateArray().Skip(28).Select(r => r.GetProperty("name").GetString()));

        // Suggested Key: busiest first (Lumen has a thread and two contacts), never one already Key.
        var suggestion = await admin.GetFromJsonAsync<JsonElement>("/api/clients/suggestion", Ct);
        Assert.Equal(("Key", 90), (suggestion.GetProperty("tier").GetString(), suggestion.GetProperty("days").GetInt32()));
        Assert.Equal(["c-lumen"], suggestion.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetString()));

        // One pick: it overrides the CRM's Key, and the source says so. An unknown tier or company is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/clients/c-bright/tier", new { tier = "Gold" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/clients/nope/tier", new { tier = "Key" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PutAsJsonAsync("/api/clients/c-bright/tier", new { tier = "Standard" }, Ct)).StatusCode);
        var picked = await SourcesHost.Json(await admin.PutAsJsonAsync("/api/clients/c-bright/tier", new { tier = "standard" }, Ct));
        Assert.Equal(("Standard", "kept", "Key", "Standard"), (picked.GetProperty("tier").GetString(), picked.GetProperty("source").GetString(),
            picked.GetProperty("crmTier").GetString(), picked.GetProperty("keptTier").GetString()));

        // Many at once; unknown ids are skipped.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/clients/tier", new { companyIds = Array.Empty<string>(), tier = "Key" }, Ct)).StatusCode);
        var bulk = await SourcesHost.Json(await admin.PostAsJsonAsync("/api/clients/tier", new { companyIds = new[] { "c-lumen", "c-north", "c-01", "ghost" }, tier = "Key" }, Ct));
        Assert.Equal(3, bulk.GetProperty("updated").GetInt32());
        var keys = await admin.GetFromJsonAsync<JsonElement>("/api/clients?tier=Key", Ct);
        Assert.Equal(["Acme 01", "Lumen Labs", "Northwind"], keys.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("name").GetString()));
        Assert.All(keys.GetProperty("items").EnumerateArray(), r => Assert.Equal("kept", r.GetProperty("source").GetString()));

        // The resolver uses the same order for senders: pick > CRM field > rule.
        await _host.AsOrgAsync(async (sp, _) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            Assert.Equal(("Standard", TierSource.Kept), (resolver.Resolve("adele@brightpath.example").Tier, resolver.Resolve("adele@brightpath.example").TierSource));
            Assert.Equal(("Key", TierSource.Kept), (resolver.Resolve("new.person@northwind.example").Tier, resolver.Resolve("new.person@northwind.example").TierSource));
            Assert.Equal((null, TierSource.None), (resolver.Resolve("x@acme02.example").Tier, resolver.Resolve("x@acme02.example").TierSource));
        });

        // Clearing the pick hands it back to the CRM.
        var cleared = await SourcesHost.Json(await admin.PutAsJsonAsync("/api/clients/c-bright/tier", new { tier = (string?)null }, Ct));
        Assert.Equal(("Key", "crm"), (cleared.GetProperty("tier").GetString(), cleared.GetProperty("source").GetString()));
        await _host.AsOrgAsync(async (sp, _) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            Assert.Equal(("Key", TierSource.Crm), (resolver.Resolve("adele@brightpath.example").Tier, resolver.Resolve("adele@brightpath.example").TierSource));
        });

        // A re-sync keeps the picks: they live in Kept, keyed by the CRM's company id.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/clients/refresh", null, Ct)).StatusCode);
        Assert.Equal(4, (await admin.GetFromJsonAsync<JsonElement>("/api/clients?tier=Key", Ct)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task The_tier_list_has_colours_renames_everywhere_and_removes_only_unused_tiers()
    {
        var admin = await _host.AdminAsync();
        var maya = await _host.MemberAsync("maya.tiers@example.com");
        var tiers = await admin.GetFromJsonAsync<JsonElement>("/api/clients/tiers", Ct);
        Assert.Equal(new (string?, string?)[] { ("Key", "accent"), ("Standard", "blue"), ("Other", "neutral") },
            tiers.EnumerateArray().Take(3).Select(t => (t.GetProperty("name").GetString(), t.GetProperty("colour").GetString())));

        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PostAsJsonAsync("/api/clients/tiers", new { name = "Gold" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/clients/tiers", new { name = "key" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/clients/tiers", new { name = "Gold", colour = "chartreuse" }, Ct)).StatusCode);
        var gold = await SourcesHost.Json(await admin.PostAsJsonAsync("/api/clients/tiers", new { name = "Gold", colour = "amber" }, Ct));
        var goldId = gold.GetProperty("id").GetGuid();

        // In use by a rule and a policy: a rename follows it there; removing it is refused.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/client-tiers", new { pattern = "gold.example", tier = "gold" }, Ct)).StatusCode);
        await _host.AsOrgAsync((_, db) =>
        {
            db.ResponsePolicies.Add(new ResponsePolicy { Name = "Gold email", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, ClientTier = "Gold", TargetMinutes = 60, DeadlineMinutes = 120 });
            return Task.CompletedTask;
        });
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/clients/tiers/{goldId}", Ct)).StatusCode);
        var renamed = await SourcesHost.Json(await admin.PutAsJsonAsync($"/api/clients/tiers/{goldId}", new { name = "Platinum" }, Ct));
        Assert.Equal(("Platinum", "amber", 1, 1), (renamed.GetProperty("name").GetString(), renamed.GetProperty("colour").GetString(),
            renamed.GetProperty("rules").GetInt32(), renamed.GetProperty("policies").GetInt32()));
        Assert.Equal(("Platinum", "Platinum"), await _host.AsOrgAsync(async (_, db) =>
            ((await db.ClientTierRules.SingleAsync(r => r.Pattern == "gold.example", Ct)).Tier, (await db.ResponsePolicies.SingleAsync(r => r.Name == "Gold email", Ct)).ClientTier)));

        // A rule naming a new tier adds it; once unused, it can go.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/client-tiers", new { pattern = "silver.example", tier = "Silver" }, Ct)).StatusCode);
        var silver = (await admin.GetFromJsonAsync<JsonElement>("/api/clients/tiers", Ct)).EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Silver");
        var rule = (await admin.GetFromJsonAsync<JsonElement>("/api/client-tiers", Ct)).GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("pattern").GetString() == "silver.example");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/client-tiers/{rule.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/clients/tiers/{silver.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        Assert.DoesNotContain("Silver", await admin.GetStringAsync("/api/clients/tiers", Ct));
        Assert.Contains("Platinum", (await admin.GetFromJsonAsync<JsonElement>("/api/policies/options", Ct)).GetProperty("tiers").EnumerateArray().Select(t => t.GetString()));
    }

    private static JsonElement Row(JsonElement page, string id) => page.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetString() == id);
}

/// <summary>Without a CRM there is nothing to fetch: an empty list that says so, and the domain rules still work.</summary>
public sealed class ClientsWithoutCrmTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task No_crm_means_an_empty_list_that_says_so_and_no_refresh()
    {
        var admin = await _host.AdminAsync();
        var page = await admin.GetFromJsonAsync<JsonElement>("/api/clients", Ct);
        Assert.False(page.GetProperty("crm").GetProperty("connected").GetBoolean());
        Assert.Equal((0, 0, 0), (page.GetProperty("total").GetInt32(), page.GetProperty("items").GetArrayLength(), page.GetProperty("crm").GetProperty("companies").GetInt32()));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/clients/refresh", null, Ct)).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/clients/suggestion", Ct)).GetProperty("items").EnumerateArray());

        // The fallback: domain rules resolve on their own.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/client-tiers", new { pattern = "halden.example", tier = "Key" }, Ct)).StatusCode);
        await _host.AsOrgAsync(async (sp, _) =>
        {
            var resolver = sp.GetRequiredService<ClientResolver>();
            await resolver.LoadAsync(Ct);
            Assert.Equal(("Key", TierSource.Rule), (resolver.Resolve("ann@halden.example").Tier, resolver.Resolve("ann@halden.example").TierSource));
        });
    }
}

/// <summary>A new org's first requests arrive together: each seeds the default tiers, none fails, and none hits the unique index.</summary>
public sealed class ClientTierSeedTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Fact]
    public async Task Concurrent_first_reads_seed_the_defaults_once_and_all_succeed()
    {
        await _host.AdminAsync();
        var errors = new ErrorLog();
        var app = _host.App.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(errors)));
        async Task<T> AsOrgAsync<T>(Func<KeptDbContext, Task<T>> work)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
            using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(await db.Organisations.Select(o => o.Id).FirstAsync(Ct)))
            {
                return await work(db);
            }
        }

        Assert.Equal(0, await AsOrgAsync(db => db.ClientTiers.CountAsync(Ct)));

        using var start = new SemaphoreSlim(0);
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(() => AsOrgAsync(async db =>
        {
            await start.WaitAsync(Ct);
            return (await ClientTierCatalog.ListAsync(db, Ct)).Select(t => t.Name).ToList();
        }), Ct)).ToList();
        start.Release(readers.Count);

        foreach (var names in await Task.WhenAll(readers)) Assert.Equal(["Key", "Standard", "Other"], names);
        Assert.Equal(3, await AsOrgAsync(db => db.ClientTiers.CountAsync(Ct)));
        Assert.Empty(errors.Messages);
    }

    /// <summary>Every error the app logs (EF logs a failed INSERT even when the caller catches it).</summary>
    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
