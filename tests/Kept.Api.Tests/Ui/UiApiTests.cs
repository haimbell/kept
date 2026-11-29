using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources;
using Kept.Api.Tests.Intake;
using Kept.Core.Intake;
using Kept.Core.Integrations;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Ui;

/// <summary>
/// What the M2 screens read beyond the intake API: the provider catalog (a new connector shows up with no UI change),
/// "planned at" on incoming work, and the MCP claim using the shared room-first rule.
/// </summary>
public sealed class UiApiTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Provider(JsonElement catalog, string provider) =>
        catalog.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("provider").GetString() == provider);

    [Fact]
    public async Task The_provider_catalog_lists_every_registered_connector_with_what_it_reads_and_how_to_connect()
    {
        var host = IntakeHost.For(factory);
        var (member, _) = await host.MemberAsync("catalog.member@example.com");
        var catalog = await member.GetFromJsonAsync<JsonElement>("/api/sources/providers", Ct);

        var gmail = Provider(catalog, "gmail");
        Assert.Equal(("Gmail", "email", "user", true), (gmail.GetProperty("name").GetProperty("en").GetString(), gmail.GetProperty("icon").GetString(),
            gmail.GetProperty("scope").GetString(), gmail.GetProperty("needsConsent").GetBoolean()));
        Assert.Equal(3, gmail.GetProperty("reads").GetArrayLength());
        Assert.False(string.IsNullOrEmpty(gmail.GetProperty("reads")[0].GetProperty("he").GetString()));
        Assert.Equal(3, gmail.GetProperty("never").GetArrayLength());
        Assert.Equal("/api/connections/google/start", gmail.GetProperty("connect").GetProperty("path").GetString());
        Assert.Equal("gmail", gmail.GetProperty("connect").GetProperty("body").GetProperty("product").GetString());
        // The test install has no Google client: people see the app isn't set up, before they click.
        Assert.Equal(("google", false), (gmail.GetProperty("app").GetString(), gmail.GetProperty("appConfigured").GetBoolean()));

        Assert.Equal("calendar", Provider(catalog, "google-calendar").GetProperty("connect").GetProperty("body").GetProperty("product").GetString());
        Assert.Equal(JsonValueKind.Null, Provider(catalog, "twenty").GetProperty("connect").ValueKind);

        // A connector registered with only its descriptor still appears, with its name and no claims.
        var chat = Provider(catalog, FakeChatConnector.Name);
        Assert.Equal(("Fake chat", "link", true), (chat.GetProperty("name").GetProperty("en").GetString(), chat.GetProperty("icon").GetString(), chat.GetProperty("needsConsent").GetBoolean()));
        Assert.Equal(0, chat.GetProperty("reads").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, chat.GetProperty("connect").ValueKind);

        // Slack and Confluence register their own descriptors, so they appear with their defaults; neither app is set up here.
        Assert.Equal("chat", Provider(catalog, "slack").GetProperty("icon").GetString());
        Assert.Equal("docs", Provider(catalog, "confluence").GetProperty("icon").GetString());
        Assert.All(catalog.GetProperty("apps").EnumerateArray(), a => Assert.False(a.GetProperty("configured").GetBoolean()));
    }

    [Fact]
    public async Task A_connectors_own_provider_info_replaces_the_default_and_admins_see_its_app_status()
    {
        var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Slack:ClientId", "slack-client");
            b.UseSetting("Slack:ClientSecret", "slack-secret");
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton(new SourceDescriptor(SignalProviders.Slack, "Slack", ConnectionScope.User, NeedsConsent: true));
                s.AddSingleton(ProviderCatalog.Defaults.Single(d => d.Provider == SignalProviders.Slack) with
                {
                    Summary = new Localized("Mentions and DMs", "אזכורים והודעות ישירות"),
                    Connect = new ProviderConnect("/api/connections/slack/start", new Dictionary<string, string> { ["team"] = "any" }),
                });
            });
        });
        await factory.ManagerAsync();
        var admin = app.CreateClient();
        (await admin.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        var catalog = await admin.GetFromJsonAsync<JsonElement>("/api/sources/providers", Ct);

        var slack = Provider(catalog, "slack");
        Assert.Equal("Mentions and DMs", slack.GetProperty("summary").GetProperty("en").GetString());
        Assert.Equal("any", slack.GetProperty("connect").GetProperty("body").GetProperty("team").GetString());
        Assert.True(slack.GetProperty("appConfigured").GetBoolean());

        var apps = catalog.GetProperty("apps").EnumerateArray().ToDictionary(a => a.GetProperty("key").GetString()!);
        Assert.True(apps["slack"].GetProperty("configured").GetBoolean());
        Assert.Equal(["slack"], apps["slack"].GetProperty("providers").EnumerateArray().Select(p => p.GetString()));
        Assert.False(apps["google"].GetProperty("configured").GetBoolean());
        Assert.False(apps["atlassian"].GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task Incoming_work_says_when_it_is_planned()
    {
        factory.NextMondayMorning();
        var host = IntakeHost.For(factory);
        var maya = await host.MemberAsync("planned.at@example.com");
        var connection = await host.ConnectChatAsync(maya.Id);
        host.Chat.Pending.Enqueue(new Signal
        {
            UserId = maya.Id,
            Provider = FakeChatConnector.Name,
            Kind = SignalKind.Mention,
            ExternalId = "planned-1",
            Url = "https://chat.example/planned-1",
            Title = "Can you review the offer?",
            Actor = new SignalActor("Dana", "dana@example.com", "@dana"),
            Channel = "#sales",
            OccurredAt = factory.Clock.GetUtcNow().AddMinutes(-5),
        });
        (await maya.Client.PostAsync($"/api/connections/{connection}/sync", null, Ct)).EnsureSuccessStatusCode();

        var item = Assert.Single((await maya.Client.GetFromJsonAsync<JsonElement>("/api/incoming?today=true", Ct)).GetProperty("items").EnumerateArray());
        var planned = item.GetProperty("work").GetProperty("plannedAt").GetDateTimeOffset();
        var first = await host.AsOrgAsync(async (_, db) => await db.ScheduledBlocks.Where(b => b.WorkItemId == item.GetProperty("work").GetProperty("id").GetGuid()).MinAsync(b => b.Start, Ct));
        Assert.Equal(first, planned);
    }

    [Fact]
    public async Task The_chatbot_claims_a_mission_by_the_same_rule_as_the_web_app()
    {
        factory.NextMondayMorning();
        var dana = await factory.ManagerAsync();
        var (omer, _) = await factory.MemberAsync("omer.mcp.claim@example.com");
        var mission = await dana.CreateTaskAsync(new { title = "Call back Lumen Labs", effortSeconds = 1800, unassigned = true });
        var tooBig = await dana.CreateTaskAsync(new
        {
            title = "Rewrite the whole price book", effortSeconds = 8 * 3600, unassigned = true, timeClass = "deadlineBound",
            deadlineAt = factory.Clock.GetUtcNow().AddHours(3),
        });
        await using var mcp = await factory.McpAsync(await omer.TokenAsync());

        var (noRoom, noRoomError) = await mcp.CallAsync("claim_mission", new { task = tooBig.ToString() });
        Assert.True(noRoomError, noRoom);
        Assert.Contains("don't have room", noRoom);

        var (claimed, error) = await mcp.CallAsync("claim_mission", new { task = mission.ToString() });
        Assert.False(error, claimed);
        Assert.StartsWith("It's yours: \"Call back Lumen Labs\"", claimed);

        var (again, againError) = await mcp.CallAsync("claim_mission", new { task = mission.ToString() });
        Assert.True(againError, again);

        await factory.AsOrgAsync(async (db, _) =>
        {
            var events = await db.PlanEvents.Where(e => e.WorkItemId == mission && e.Kind == Kept.Core.Planning.PlanEventKind.Claimed).ToListAsync(Ct);
            Assert.Single(events);
            Assert.True(await db.ScheduledBlocks.AnyAsync(b => b.WorkItemId == mission, Ct));
            Assert.Null((await db.WorkItems.SingleAsync(w => w.Id == tooBig, Ct)).OwnerId);
        });
    }
}
