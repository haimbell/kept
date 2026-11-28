using Kept.Core.People;

namespace Kept.Core.Tests.Load;

/// <summary>Edge cases of target resolution the manager screens rely on (see also Domain/LoadTargetTests).</summary>
public sealed class TargetResolutionTests
{
    private static readonly Guid Maya = Guid.NewGuid();
    private static readonly Guid Tom = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid Support = Guid.NewGuid();
    private static readonly DateOnly On = new(2026, 12, 3);

    [Fact]
    public void Someone_else_s_person_range_does_not_apply()
    {
        LoadTarget[] targets =
        [
            new() { Scope = LoadTargetScope.Organisation, MinPercent = 50, MaxPercent = 80 },
            new() { Scope = LoadTargetScope.Person, UserId = Tom, MinPercent = 10, MaxPercent = 20 },
        ];

        Assert.Equal((50, 80, LoadTargetScope.Organisation), Pick(LoadTargets.Resolve(targets, Maya, null, [], On)));
    }

    [Fact]
    public void A_range_until_a_date_still_applies_on_that_date()
    {
        LoadTarget[] targets =
        [
            new() { Scope = LoadTargetScope.Organisation, MinPercent = 50, MaxPercent = 80 },
            new() { Scope = LoadTargetScope.Person, UserId = Maya, MinPercent = 30, MaxPercent = 70, Until = On },
        ];

        Assert.Equal((30, 70, LoadTargetScope.Person), Pick(LoadTargets.Resolve(targets, Maya, null, [], On)));
        Assert.Equal((50, 80, LoadTargetScope.Organisation), Pick(LoadTargets.Resolve(targets, Maya, null, [], On.AddDays(1))));
    }

    [Fact]
    public void In_two_teams_the_stricter_team_range_wins()
    {
        LoadTarget[] targets =
        [
            new() { Scope = LoadTargetScope.Team, TeamId = Sales, MinPercent = 55, MaxPercent = 80 },
            new() { Scope = LoadTargetScope.Team, TeamId = Support, MinPercent = 65, MaxPercent = 90 },
        ];

        Assert.Equal((65, 90, LoadTargetScope.Team), Pick(LoadTargets.Resolve(targets, Maya, null, [Sales, Support], On)));
    }

    [Fact]
    public void A_role_range_needs_the_person_to_have_that_role()
    {
        LoadTarget[] targets =
        [
            new() { Scope = LoadTargetScope.Team, TeamId = Sales, MinPercent = 55, MaxPercent = 80 },
            new() { Scope = LoadTargetScope.Role, Role = "Account owner", MinPercent = 60, MaxPercent = 85 },
        ];

        Assert.Equal((55, 80, LoadTargetScope.Team), Pick(LoadTargets.Resolve(targets, Maya, "Sales rep", [Sales], On)));
        Assert.Equal((60, 85, LoadTargetScope.Role), Pick(LoadTargets.Resolve(targets, Maya, "Account owner", [Sales], On)));
    }

    private static (int, int, LoadTargetScope) Pick(LoadRange? range) => (range!.MinPercent, range.MaxPercent, range.From);
}
