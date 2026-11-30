using Kept.Api.Demo;
using Microsoft.Extensions.Configuration;

namespace Kept.Api.Tests;

/// <summary>Demo:Now stops the server clock for repeatable screenshots; without it the clock is the system's.</summary>
public sealed class DemoClockTests
{
    private static IConfiguration Config(string? now) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Demo:Now"] = now }).Build();

    [Fact]
    public void Stops_at_Demo_Now()
    {
        var clock = DemoClock.From(Config("2026-12-03T08:30:00Z"));

        Assert.Equal(new DateTimeOffset(2026, 12, 3, 8, 30, 0, TimeSpan.Zero), clock.GetUtcNow());
        Assert.Equal(clock.GetUtcNow(), clock.GetUtcNow());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Is_the_system_clock_without_Demo_Now(string? now) => Assert.Same(TimeProvider.System, DemoClock.From(Config(now)));
}
