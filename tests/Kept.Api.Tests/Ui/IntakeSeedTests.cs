using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kept.Api.Demo;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Ui;

/// <summary>seed-demo's intake part: Maya's Gmail and Calendar sent things in today, so the Incoming feed and Sources strip show content.</summary>
public sealed partial class IntakeSeedTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("password: (\\S+)")]
    private static partial Regex PasswordLine();

    [Fact]
    public async Task Maya_sees_todays_incoming_from_gmail_and_calendar_with_what_intake_did()
    {
        var output = new StringWriter();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await DemoSeed.RunAsync(scope.ServiceProvider, output, Ct));
        }

        var maya = factory.CreateClient();
        (await maya.PostAsJsonAsync("/api/auth/login", new { email = "maya@halden.example", password = PasswordLine().Match(output.ToString()).Groups[1].Value }, Ct))
            .EnsureSuccessStatusCode();

        // Slack and Confluence seed their own signals; this test covers Gmail and Calendar.
        var items = (await maya.GetFromJsonAsync<JsonElement>("/api/incoming?today=true", Ct)).GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("provider").GetString() is "gmail" or "google-calendar").ToList();
        Assert.Equal(5, items.Count);
        Assert.Equal(["calendar", "created", "ignored", "linked", "linked"], items.Select(i => i.GetProperty("outcome").GetString()).Order());
        Assert.All(items, i => Assert.False(string.IsNullOrEmpty(i.GetProperty("reason").GetString())));
        var created = items.Single(i => i.GetProperty("outcome").GetString() == "created");
        Assert.Equal("Confirm the seat count with Adèle · Brightpath", created.GetProperty("work").GetProperty("title").GetString());
        Assert.Contains(created.GetProperty("sources").EnumerateArray(), s => s.GetProperty("provider").GetString() == "gmail" && s.GetProperty("url").GetString()!.StartsWith("https://mail.google.com/"));

        var status = await maya.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        var gmail = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "gmail");
        Assert.True(gmail.GetProperty("connected").GetBoolean());
        Assert.Equal(4, gmail.GetProperty("today").GetProperty("received").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, gmail.GetProperty("lastSyncAt").ValueKind);
        Assert.True(status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "google-calendar").GetProperty("connected").GetBoolean());
    }
}
