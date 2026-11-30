using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kept.Api.Demo;
using Kept.Core.Scheduling;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>seed-demo gives the Team screen what the design shows: Tom over for weeks, Sam under, Noa and Maya in range.</summary>
public sealed partial class ManagerSeedTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("password: (\\S+)")]
    private static partial Regex PasswordLine();

    [Fact]
    public async Task The_demo_team_has_varied_load_with_history()
    {
        var output = new StringWriter();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await DemoSeed.RunAsync(scope.ServiceProvider, output, Ct));
        }

        var dana = factory.CreateClient();
        (await dana.PostAsJsonAsync("/api/auth/login", new { email = "dana@halden.example", password = PasswordLine().Match(output.ToString()).Groups[1].Value }, Ct)).EnsureSuccessStatusCode();
        var team = (await dana.GetFromJsonAsync<JsonElement>("/api/teams", Ct)).EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Sales");

        // The week before the demo week is all actuals, so it doesn't depend on the day the test runs.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var demoWeek = PlanningCalendar.WeekStart(today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? today.AddDays(2) : today, DayOfWeek.Monday);
        var load = await dana.GetFromJsonAsync<JsonElement>($"/api/teams/{team.GetProperty("id").GetGuid()}/load?start={demoWeek.AddDays(-7):yyyy-MM-dd}", Ct);
        var rows = load.GetProperty("members").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!, m => m);

        Assert.Equal(["Maya Cohen", "Noa Peretz", "Sam Ortiz", "Tom Weiss"], rows.Keys.Order());
        TestContext.Current.SendDiagnosticMessage(rows["Noa Peretz"].ToString());
        Console.WriteLine("NOA " + rows["Noa Peretz"].ToString());
        string Status(string name) => rows[name].GetProperty("load").GetProperty("status").GetString()!;
        Assert.Equal(("over", "under", "inRange", "inRange"), (Status("Tom Weiss"), Status("Sam Ortiz"), Status("Noa Peretz"), Status("Maya Cohen")));
        Assert.True(rows["Tom Weiss"].GetProperty("load").GetProperty("weeks").GetInt32() >= 2);
        Assert.True(rows["Tom Weiss"].GetProperty("load").GetProperty("flagged").GetBoolean());
        Assert.True(rows["Sam Ortiz"].GetProperty("partTime").GetBoolean());
        Assert.Equal("person", rows["Noa Peretz"].GetProperty("load").GetProperty("range").GetProperty("from").GetString());
        Assert.True(rows["Maya Cohen"].GetProperty("connected").GetProperty("mailbox").GetBoolean());
        Assert.False(rows["Sam Ortiz"].GetProperty("connected").GetProperty("mailbox").GetBoolean());

        var tom = rows["Tom Weiss"].GetProperty("userId").GetGuid();
        var history = await dana.GetFromJsonAsync<JsonElement>($"/api/people/{tom}/history", Ct);
        Assert.Equal(11, history.GetProperty("commitments").GetProperty("kept").GetInt32());
        Assert.Equal(1.3, history.GetProperty("estimateRatio").GetDouble());
    }
}
