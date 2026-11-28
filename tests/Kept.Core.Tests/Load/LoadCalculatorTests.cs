using Kept.Core.Calendar;
using Kept.Core.Load;
using Kept.Core.People;
using Kept.Core.Scheduling;

namespace Kept.Core.Tests.Load;

public sealed class LoadCalculatorTests
{
    // Monday 30 November 2026, UTC so the arithmetic reads plainly.
    private static readonly DateOnly Monday = new(2026, 11, 30);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;

    private static DateTimeOffset At(int day, string hhmm) => PlanningCalendar.At(Monday.AddDays(day), TimeOnly.Parse(hhmm), Zone);

    private static Interval Span(int day, string from, string to) => new(At(day, from), At(day, to));

    /// <summary>One day, 9:00–17:00 (480 minutes), "now" at the end of the week unless given.</summary>
    private static LoadInput Day(
        IEnumerable<Interval>? blocks = null,
        IEnumerable<LoadEvent>? events = null,
        IEnumerable<ConstantWindow>? constants = null,
        IEnumerable<(DateTimeOffset, DateTimeOffset?)>? entries = null,
        DateTimeOffset? now = null)
    {
        var days = PlanningCalendar.Days(Monday, 1, Zone);
        return new LoadInput
        {
            Days = days,
            Working = PlanningCalendar.Working(WorkingPeriod.DefaultWeek(), days, Zone),
            Blocks = [.. blocks ?? []],
            Events = [.. events ?? []],
            Constants = [.. constants ?? []],
            TimeEntries = [.. entries ?? []],
            Now = now ?? At(7, "00:00"),
        };
    }

    private static LoadEvent Meeting(string from, string to) => new(At(0, from), At(0, to), CalendarEventKind.Meeting);

    public static TheoryData<string, LoadInput, int, int, int?> Cases => new()
    {
        { "an empty day is 0%", Day(), 480, 0, 0 },
        { "meetings and blocks are work", Day(blocks: [Span(0, "10:00", "12:00")], events: [Meeting("13:00", "14:00")]), 480, 180, 38 },
        { "overlaps are counted once", Day(blocks: [Span(0, "10:00", "12:00")], entries: [(At(0, "11:00"), At(0, "12:30"))]), 480, 150, 31 },
        { "a running time entry ends now", Day(entries: [(At(0, "09:00"), null)], now: At(0, "11:00")), 480, 120, 25 },
        { "constants come off available, never count as work",
            Day(blocks: [Span(0, "09:00", "13:00")], constants: [new(Guid.NewGuid(), At(0, "12:00"), At(0, "14:00"), 60)]), 420, 240, 57 },
        { "leave takes time out of the day", Day(blocks: [Span(0, "09:00", "11:00")], events: [new(At(0, "13:00"), At(0, "17:00"), CalendarEventKind.Leave)]), 240, 120, 50 },
        { "a constant inside leave holds no room",
            Day(events: [new(At(0, "12:00"), At(0, "17:00"), CalendarEventKind.Leave)], constants: [new(Guid.NewGuid(), At(0, "15:30"), At(0, "16:15"), 45)]), 180, 0, 0 },
        { "a whole day off has no load", Day(events: [new(At(0, "00:00"), At(1, "00:00"), CalendarEventKind.Holiday)]), 0, 0, null },
        { "overtime counts and can pass 100%", Day(blocks: [Span(0, "08:00", "18:00")]), 480, 600, 125 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Load_is_work_over_available_time(string because, LoadInput input, int available, int work, int? percent)
    {
        var day = Assert.Single(LoadCalculator.Days(input));

        Assert.True((available, work, percent) == (day.AvailableMinutes, day.WorkMinutes, day.Percent), $"{because}: got {day}");
    }

    [Fact]
    public void A_week_is_the_sum_of_its_days_not_the_average_of_percentages()
    {
        var days = PlanningCalendar.Days(Monday, 7, Zone);
        var input = new LoadInput
        {
            Days = days,
            Working = PlanningCalendar.Working(WorkingPeriod.DefaultWeek(), days, Zone),
            // Monday full, Tuesday empty, the rest at half.
            Blocks = [Span(0, "09:00", "17:00"), Span(2, "09:00", "13:00"), Span(3, "09:00", "13:00"), Span(4, "09:00", "13:00")],
            Now = At(7, "00:00"),
        };

        var week = LoadCalculator.Week(Monday, input);

        Assert.Equal(7, week.Days.Count);
        Assert.Equal(5 * 480, week.AvailableMinutes);
        Assert.Equal(480 + 3 * 240, week.WorkMinutes);
        Assert.Equal(50, week.Percent);
        Assert.True(week.Days[5].Off);
        Assert.Null(week.Days[5].Percent);
    }

    [Theory]
    [InlineData(null, LoadStatus.Unknown)]
    [InlineData(59, LoadStatus.Under)]
    [InlineData(60, LoadStatus.InRange)]
    [InlineData(85, LoadStatus.InRange)]
    [InlineData(86, LoadStatus.Over)]
    public void Load_is_classified_against_the_range(int? percent, LoadStatus expected) =>
        Assert.Equal(expected, LoadCalculator.Classify(percent, new LoadRange(60, 85, LoadTargetScope.Role, Guid.NewGuid())));

    [Fact]
    public void Without_a_range_nothing_is_classified() => Assert.Equal(LoadStatus.Unknown, LoadCalculator.Classify(120, null));

    [Fact]
    public void A_week_with_no_recorded_work_is_no_data_not_under()
    {
        var range = new LoadRange(50, 80, LoadTargetScope.Organisation, Guid.NewGuid());
        var empty = new WeekLoad(Monday, LoadCalculator.Days(Day()));
        var light = new WeekLoad(Monday, LoadCalculator.Days(Day(blocks: [Span(0, "09:00", "10:00")])));

        Assert.Equal(LoadStatus.Unknown, LoadCalculator.Classify(empty, range));
        Assert.Equal(LoadStatus.Under, LoadCalculator.Classify(light, range));
    }

    [Theory]
    [InlineData(new[] { LoadStatus.Over }, LoadStatus.Over, 1, false)]
    [InlineData(new[] { LoadStatus.Over, LoadStatus.Over, LoadStatus.Over, LoadStatus.InRange }, LoadStatus.Over, 3, true)]
    [InlineData(new[] { LoadStatus.Under, LoadStatus.Under }, LoadStatus.Under, 2, true)]
    [InlineData(new[] { LoadStatus.InRange, LoadStatus.Over, LoadStatus.Over }, LoadStatus.InRange, 1, false)]
    [InlineData(new[] { LoadStatus.Over, LoadStatus.Under, LoadStatus.Over }, LoadStatus.Over, 1, false)]
    public void Only_two_weeks_outside_the_range_are_flagged(LoadStatus[] newestFirst, LoadStatus status, int weeks, bool flagged)
    {
        var standing = LoadCalculator.Standing(newestFirst);

        Assert.Equal((status, weeks, flagged), (standing.Status, standing.Weeks, standing.Flagged));
    }
}
