using Kept.Core.Policies;

namespace Kept.Core.Tests.Policies;

/// <summary>Assignment strategies, capacity first: only people with room before the target are chosen.</summary>
public sealed class AssignmentTests
{
    private static readonly Guid Maya = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Tom = new("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Noa = new("00000000-0000-0000-0000-000000000003");
    private static readonly Guid Dana = new("00000000-0000-0000-0000-000000000009");

    private static AssignmentCandidate Free(Guid id, int load = 0) => new(id, true, false, load);
    private static AssignmentCandidate Full(Guid id) => new(id, false, false, 2000);
    private static AssignmentCandidate Away(Guid id) => new(id, true, true, 0);

    [Fact]
    public void Named_person_with_room_gets_it() =>
        Assert.Equal(new AssignmentDecision(Maya, AssignmentReason.Strategy), Assignment.Decide(AssignmentStrategy.NamedPerson, [Free(Maya)], [], Free(Dana), null));

    [Fact]
    public void Crm_owner_first_then_the_recipient()
    {
        Assert.Equal(Tom, Assignment.Decide(AssignmentStrategy.CrmOwner, [Free(Tom), Free(Maya)], [], null, null).OwnerId);
        Assert.Equal(Maya, Assignment.Decide(AssignmentStrategy.CrmOwner, [Full(Tom), Free(Maya)], [], null, null).OwnerId);
    }

    [Fact]
    public void The_recipient_keeps_a_message_sent_to_them_even_without_room()
    {
        // Only the person messaged or mentioned can answer it: no backup, no unassigned mission.
        Assert.Equal(new AssignmentDecision(Maya, AssignmentReason.Strategy), Assignment.Decide(AssignmentStrategy.Recipient, [Free(Maya)], [], Free(Dana), null));
        Assert.Equal(new AssignmentDecision(Maya, AssignmentReason.Strategy), Assignment.Decide(AssignmentStrategy.Recipient, [Full(Maya)], [], Free(Dana), null));
        Assert.Equal(Maya, Assignment.Decide(AssignmentStrategy.Recipient, [Away(Maya)], [], Free(Dana), null).OwnerId);
    }

    [Fact]
    public void An_owner_away_hands_it_to_the_backup() =>
        Assert.Equal(new AssignmentDecision(Dana, AssignmentReason.Backup), Assignment.Decide(AssignmentStrategy.NamedPerson, [Away(Maya)], [], Free(Dana), null));

    [Fact]
    public void Nobody_with_room_is_an_unassigned_mission()
    {
        Assert.Equal(new AssignmentDecision(null, AssignmentReason.Unassigned), Assignment.Decide(AssignmentStrategy.NamedPerson, [Full(Maya)], [], Full(Dana), null));
        Assert.Null(Assignment.Decide(AssignmentStrategy.RoundRobin, [], [Full(Maya), Away(Tom)], null, null).OwnerId);
    }

    [Fact]
    public void Unassigned_strategy_never_assigns() =>
        Assert.Equal(AssignmentReason.Unassigned, Assignment.Decide(AssignmentStrategy.Unassigned, [Free(Maya)], [Free(Tom)], Free(Dana), null).Reason);

    public static TheoryData<Guid?, Guid> RoundRobinCases => new()
    {
        { null, Maya },
        { Maya, Tom },
        { Tom, Noa },
        { Noa, Maya },
    };

    [Theory]
    [MemberData(nameof(RoundRobinCases))]
    public void Round_robin_takes_the_next_after_the_cursor(Guid? last, Guid expected) =>
        Assert.Equal(expected, Assignment.Decide(AssignmentStrategy.RoundRobin, [], [Free(Maya), Free(Tom), Free(Noa)], null, last).OwnerId);

    [Fact]
    public void Round_robin_skips_people_without_room() =>
        Assert.Equal(Noa, Assignment.Decide(AssignmentStrategy.RoundRobin, [], [Free(Maya), Full(Tom), Free(Noa)], null, Maya).OwnerId);

    [Fact]
    public void Least_loaded_picks_the_lightest_week_among_those_with_room()
    {
        var pool = new[] { Free(Maya, 900), Free(Tom, 300), Full(Noa) };
        Assert.Equal(Tom, Assignment.Decide(AssignmentStrategy.LeastLoaded, [], pool, null, null).OwnerId);
        Assert.Equal(Tom, Assignment.Decide(AssignmentStrategy.ByRole, [], pool, null, null).OwnerId);
    }
}
