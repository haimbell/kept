using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

public sealed class IntervalMathTests
{
    public static TheoryData<string[], string[], string[]> Subtractions => new()
    {
        { ["09:00", "17:00"], [], ["09:00–17:00"] },
        { ["09:00", "17:00"], ["10:00", "11:00"], ["09:00–10:00", "11:00–17:00"] },
        { ["09:00", "17:00"], ["08:00", "09:30", "16:30", "18:00"], ["09:30–16:30"] },
        { ["09:00", "17:00"], ["10:00", "12:00", "11:00", "13:00"], ["09:00–10:00", "13:00–17:00"] },
        { ["09:00", "10:00"], ["09:00", "10:00"], [] },
    };

    [Theory]
    [MemberData(nameof(Subtractions))]
    public void Subtract_removes_every_cut(string[] from, string[] cuts, string[] expected)
    {
        var remove = cuts.Chunk(2).Select(c => I(c[0], c[1]));

        var result = IntervalMath.Subtract([I(from[0], from[1])], remove);

        Assert.Equal(expected, result.Formats());
    }

    [Fact]
    public void Normalise_merges_touching_and_overlapping()
    {
        var result = IntervalMath.Normalise([I("11:00", "12:00"), I("09:00", "10:00"), I("10:00", "10:30"), I("10:15", "10:45")]);

        Assert.Equal(["09:00–10:45", "11:00–12:00"], result.Formats());
    }
}
