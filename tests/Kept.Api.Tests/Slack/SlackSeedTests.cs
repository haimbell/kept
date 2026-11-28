using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kept.Api.Demo;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Slack;

/// <summary>seed-demo's Slack part: Maya's Incoming feed has Slack signals, through the real intake path.</summary>
public sealed partial class SlackSeedTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("password: (\\S+)")]
    private static partial Regex PasswordLine();

    [Fact]
    public async Task The_demo_has_slack_signals_in_mayas_incoming_feed()
    {
        var output = new StringWriter();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await DemoSeed.RunAsync(scope.ServiceProvider, output, Ct));
        }

        var maya = factory.CreateClient();
        (await maya.PostAsJsonAsync("/api/auth/login", new { email = "maya@halden.example", password = PasswordLine().Match(output.ToString()).Groups[1].Value }, Ct)).EnsureSuccessStatusCode();
        var items = (await maya.GetFromJsonAsync<JsonElement>("/api/incoming?provider=slack&today=true", Ct)).GetProperty("items").EnumerateArray().ToList();
        Assert.True(items.Count >= 5);
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "messageAwaitingReply" && i.GetProperty("outcome").GetString() == "created");
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "mention");
        Assert.Contains(items, i => i.GetProperty("suggestDone").GetBoolean());
        Assert.All(items, i => Assert.StartsWith("https://halden.slack.com/", i.GetProperty("url").GetString() ?? "https://halden.slack.com/", StringComparison.Ordinal));

        var status = await maya.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        Assert.True(status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "slack").GetProperty("connected").GetBoolean());
    }
}
