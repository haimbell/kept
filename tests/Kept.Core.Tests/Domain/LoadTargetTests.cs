using Kept.Core.People;

namespace Kept.Core.Tests.Domain;

public sealed class LoadTargetTests
{
    private static readonly Guid Maya = Guid.NewGuid();
    private static readonly Guid Noa = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();

    private static readonly LoadTarget[] Targets =
    [
        new() { Scope = LoadTargetScope.Organisation, MinPercent = 50, MaxPercent = 80 },
        new() { Scope = LoadTargetScope.Team, TeamId = Sales, MinPercent = 55, MaxPercent = 80 },
        new() { Scope = LoadTargetScope.Role, Role = "Account owner", MinPercent = 60, MaxPercent = 85 },
        new() { Scope = LoadTargetScope.Person, UserId = Noa, MinPercent = 30, MaxPercent = 70, Until = new DateOnly(2027, 1, 15) },
    ];

    public static TheoryData<string, Guid, string?, bool, string, int, int> Cases => new()
    {
        { "person beats everything", Noa, "Account owner", true, "2026-12-03", 30, 70 },
        { "an expired person range falls back", Noa, null, true, "2027-02-01", 55, 80 },
        { "role beats team", Maya, "account owner", true, "2026-12-03", 60, 85 },
        { "team beats org", Maya, "Analyst", true, "2026-12-03", 55, 80 },
        { "org when nothing more specific", Maya, null, false, "2026-12-03", 50, 80 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_most_specific_range_wins(string because, Guid user, string? role, bool inSales, string on, int min, int max)
    {
        var range = LoadTargets.Resolve(Targets, user, role, inSales ? [Sales] : [], DateOnly.Parse(on));

        Assert.True((min, max) == (range!.MinPercent, range.MaxPercent), because);
    }

    [Fact]
    public void No_targets_means_no_range() =>
        Assert.Null(LoadTargets.Resolve([], Maya, null, [], new DateOnly(2026, 12, 3)));
}
