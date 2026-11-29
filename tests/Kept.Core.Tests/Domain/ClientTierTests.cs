using Kept.Core.Policies;

namespace Kept.Core.Tests.Domain;

public sealed class ClientTierTests
{
    private static readonly ClientTierRule[] Rules =
    [
        new() { Pattern = "brightpath.com", Tier = "Key account" },
        new() { Pattern = "*@halden.co", Tier = "Standard" },
        new() { Pattern = "eu.halden.co", Tier = "Key account" },
        new() { Pattern = "ceo@lumen.io", Tier = "Key account" },
        new() { Pattern = "lumen.io", Tier = "Standard" },
    ];

    [Theory]
    [InlineData("lina@brightpath.com", null, "Key account")]
    [InlineData("Lina@BrightPath.com ", null, "Key account")]
    [InlineData("ops@mail.brightpath.com", null, "Key account")]
    [InlineData("x@notbrightpath.com", null, null)]
    [InlineData("dan@halden.co", null, "Standard")]
    [InlineData("dan@eu.halden.co", null, "Key account")]
    [InlineData("ceo@lumen.io", null, "Key account")]
    [InlineData("dev@lumen.io", null, "Standard")]
    [InlineData("dev@lumen.io", "Strategic", "Strategic")]
    [InlineData("not-an-email", null, null)]
    public void Tiers_come_from_rules_and_the_crm_can_override(string email, string? crm, string? expected) =>
        Assert.Equal(expected, ClientTiers.Resolve(email, Rules, crm));

    [Theory]
    [InlineData("dev@lumen.io", null, null, "Standard", TierSource.Rule)]
    [InlineData("dev@lumen.io", "Strategic", null, "Strategic", TierSource.Crm)]
    [InlineData("dev@lumen.io", "Strategic", "Key", "Key", TierSource.Kept)]
    [InlineData("dev@lumen.io", null, "Other", "Other", TierSource.Kept)]
    [InlineData("x@unknown.example", " ", "", null, TierSource.None)]
    public void A_pick_in_kept_beats_the_crm_field_which_beats_the_rules(string email, string? crm, string? kept, string? expected, TierSource source) =>
        Assert.Equal((expected, source), ClientTiers.Resolve(email, Rules, crm, kept));
}
