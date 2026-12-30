using Kept.Core.Calendar;

namespace Kept.Core.Tests.Domain;

public sealed class TimeOffTitleTests
{
    private const string Me = "Tom Levi";
    private static readonly string[] Others = ["Dana Katz", "Tom Peretz"];

    [Theory]
    [InlineData("OOO")]
    [InlineData("O.O.O.")]
    [InlineData("🌴 Out of Office 🌴")]
    [InlineData("out of the office until 4 January")]
    [InlineData("I'm on annual leave")]
    [InlineData("I am on leave")]
    [InlineData("Vacation in Greece")]
    [InlineData("Tom OOO")]
    [InlineData("Tom’s vacation")]
    [InlineData("OOO - Tom Levi")]
    [InlineData("OOO 28/12 - 1/1")]
    [InlineData("Day off")]
    [InlineData("חופשה")]
    [InlineData("אני בחופש")]
    [InlineData("מחוץ למשרד עד יום ראשון")]
    public void The_persons_own_time_off_says_away(string title) => Assert.True(TimeOffTitle.SaysAway(title, Me, false, Others));

    [Theory]
    [InlineData("Dana OOO")]
    [InlineData("OOO: Dana")]
    [InlineData("Dana's vacation")]
    [InlineData("April OOO")]
    [InlineData("דנה בחופשה")]
    [InlineData("Vacation policy review")]
    [InlineData("Plan vacation")]
    [InlineData("Team day off?")]
    [InlineData("OOO half day")]
    [InlineData("OOO from 14:00")]
    [InlineData("OOO until 3pm")]
    [InlineData("OOO morning")]
    [InlineData("WFH")]
    [InlineData("Holiday")]
    [InlineData("Dana's birthday")]
    [InlineData("")]
    public void Someone_elses_time_off_and_other_subjects_do_not(string title) => Assert.False(TimeOffTitle.SaysAway(title, Me, false, Others));

    [Theory]
    [InlineData("OOO", false)]
    [InlineData("Dana OOO", false)]
    [InlineData("Tom Levi OOO", true)]
    [InlineData("Levi OOO", true)]
    // Two people are called Tom, so the first name alone doesn't say whose it is.
    [InlineData("Tom OOO", false)]
    public void An_event_someone_else_made_has_to_name_the_person(string title, bool away) =>
        Assert.Equal(away, TimeOffTitle.SaysAway(title, Me, true, Others));
}
