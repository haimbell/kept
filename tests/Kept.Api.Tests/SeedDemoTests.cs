using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kept.Api.Demo;
using Kept.Core.Scheduling;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>seed-demo on an empty install: Halden Group with Maya's week, ready to sign in to and plan.</summary>
public sealed partial class SeedDemoTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("password: (\\S+)")]
    private static partial Regex PasswordLine();

    [Fact]
    public async Task Seeds_an_empty_install_once_and_the_demo_week_plans()
    {
        var output = new StringWriter();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await DemoSeed.RunAsync(scope.ServiceProvider, output, Ct));
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(1, await DemoSeed.RunAsync(scope.ServiceProvider, TextWriter.Null, Ct));
        }

        var password = PasswordLine().Match(output.ToString()).Groups[1].Value;
        var maya = factory.CreateClient();
        (await maya.PostAsJsonAsync("/api/auth/login", new { email = "maya@halden.example", password }, Ct)).EnsureSuccessStatusCode();
        var me = await maya.GetFromJsonAsync<JsonElement>("/api/me", Ct);
        Assert.Equal("Sales", me.GetProperty("teams")[0].GetProperty("name").GetString());

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var monday = PlanningCalendar.WeekStart(today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? today.AddDays(2) : today, DayOfWeek.Monday);
        var week = await maya.GetFromJsonAsync<JsonElement>($"/api/week?start={monday:yyyy-MM-dd}", Ct);
        var thursday = week.GetProperty("days")[3];
        Assert.Contains(thursday.GetProperty("events").EnumerateArray(), e => e.GetProperty("title").GetString() == "Client call · Halden & Co");
        Assert.Contains(thursday.GetProperty("constants").EnumerateArray(), c => c.GetProperty("name").GetString() == "Lunch");
        Assert.NotEqual(0, week.GetProperty("days").EnumerateArray().Sum(d => d.GetProperty("blocks").GetArrayLength()));
    }
}
