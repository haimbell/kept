using System.Globalization;

namespace Kept.Api.Demo;

/// <summary>
/// The server's clock stopped at <c>Demo:Now</c> (an instant such as <c>2026-12-03T08:30:00Z</c>), so <c>seed-demo</c>
/// and the app agree on one moment of the demo week and the docs screenshots come out the same on every run (a running
/// clock would plan from whenever the page loaded). Unset, the clock is the system's. Never set it on a real install:
/// plans, deadlines and escalations follow it, and time stands still.
/// </summary>
public sealed class DemoClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    /// <summary>The system clock, or a demo clock when <c>Demo:Now</c> is set.</summary>
    public static TimeProvider From(IConfiguration configuration) =>
        configuration["Demo:Now"] is { Length: > 0 } now ? new DemoClock(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture)) : System;
}
