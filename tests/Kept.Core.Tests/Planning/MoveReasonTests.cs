using Kept.Core.Planning;

namespace Kept.Core.Tests.Planning;

public sealed class MoveReasonTests
{
    private static readonly DateTimeOffset Deadline = new(2026, 12, 3, 13, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-30, false)] // ends before the deadline
    [InlineData(0, false)]   // ends right at it
    [InlineData(1, true)]    // a minute past
    public void The_window_ends_at_the_deadline(int minutes, bool past) =>
        Assert.Equal(past, MoveReasons.IsPastWindow(Deadline.AddMinutes(minutes), Deadline));

    [Fact]
    public void Without_a_deadline_or_commitment_there_is_no_window() =>
        Assert.False(MoveReasons.IsPastWindow(Deadline.AddDays(30), MoveReasons.WindowEnd(null, null)));

    [Fact]
    public void The_deadline_wins_over_a_commitment() =>
        Assert.Equal(Deadline, MoveReasons.WindowEnd(Deadline, Deadline.AddHours(-2)));

    [Theory]
    [InlineData(false, null, null, true)]
    [InlineData(false, "outOfOffice", null, true)]
    [InlineData(false, "nonsense", null, false)]
    [InlineData(true, null, null, false)]
    [InlineData(true, "outOfOffice", null, true)]
    [InlineData(true, "waitingOnSomeone", "Lina", true)]
    [InlineData(true, "agreedWithManager", null, true)]
    [InlineData(true, "other", null, false)]
    [InlineData(true, "other", "  ", false)]
    [InlineData(true, "other", "Client asked for Monday", true)]
    public void A_reason_is_needed_only_past_the_window(bool pastWindow, string? code, string? note, bool ok) =>
        Assert.Equal(ok, MoveReasons.Validate(pastWindow, code, note) is null);

    [Fact]
    public void Notes_stay_short() =>
        Assert.NotNull(MoveReasons.Validate(false, null, new string('x', MoveReasons.MaxNoteLength + 1)));
}
