using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kept.Api.Demo;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.GitHub;

/// <summary>seed-demo's GitHub part: Maya's Incoming feed has GitHub signals, through the real intake path.</summary>
public sealed partial class GitHubSeedTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("password: (\\S+)")]
    private static partial Regex PasswordLine();

    [Fact]
    public async Task The_demo_has_github_signals_in_mayas_incoming_feed()
    {
        var output = new StringWriter();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await DemoSeed.RunAsync(scope.ServiceProvider, output, Ct));
        }

        var maya = factory.CreateClient();
        (await maya.PostAsJsonAsync("/api/auth/login", new { email = "maya@halden.example", password = PasswordLine().Match(output.ToString()).Groups[1].Value }, Ct)).EnsureSuccessStatusCode();
        var items = (await maya.GetFromJsonAsync<JsonElement>("/api/incoming?provider=github&pageSize=100", Ct)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["assignedIssue", "mention", "reviewRequest"], items.Select(i => i.GetProperty("kind").GetString()).Order().ToArray());
        Assert.Contains(items, i => i.GetProperty("suggestDone").GetBoolean());
        Assert.All(items, i => Assert.StartsWith("https://github.com/halden/", i.GetProperty("url").GetString(), StringComparison.Ordinal));

        var status = await maya.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        Assert.True(status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "github").GetProperty("connected").GetBoolean());
    }
}
