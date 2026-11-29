using Kept.Core.People;
using Kept.Core.Scheduling;

namespace Kept.Core.Tests.Scheduling;

public sealed class PlanningCalendarTests
{
    private static readonly TimeZoneInfo Jerusalem = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
    private static readonly TimeZoneInfo Malta = TimeZoneInfo.FindSystemTimeZoneById("Europe/Malta");

    [Theory]
    [InlineData("2026-12-03", "2026-11-30")]
    [InlineData("2026-11-30", "2026-11-30")]
    [InlineData("2026-12-06", "2026-11-30")]
    [InlineData("2026-12-07", "2026-12-07")]
    public void The_planning_week_starts_on_monday(string date, string monday) =>
        Assert.Equal(DateOnly.Parse(monday), PlanningCalendar.WeekStart(DateOnly.Parse(date)));

    [Fact]
    public void Working_hours_follow_the_persons_time_zone()
    {
        var days = PlanningCalendar.Days(new DateOnly(2026, 12, 3), 1, Jerusalem);
        var working = PlanningCalendar.Working(WorkingPeriod.DefaultWeek(), days, Jerusalem);

        var day = Assert.Single(working);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 7, 0, 0, TimeSpan.Zero), day.Start); // 09:00 at UTC+2
        Assert.Equal(480, day.Minutes);
    }

    [Fact]
    public void A_split_day_and_a_sunday_to_thursday_week_are_honoured()
    {
        var periods = new List<WorkingPeriod>
        {
            new() { Day = DayOfWeek.Sunday, Start = new(8, 0), End = new(12, 0) },
            new() { Day = DayOfWeek.Sunday, Start = new(13, 0), End = new(17, 0) },
            new() { Day = DayOfWeek.Friday, Start = new(9, 0), End = new(9, 0) },
        };
        var days = PlanningCalendar.Days(new DateOnly(2026, 12, 4), 3, Jerusalem); // Fri, Sat, Sun

        var working = PlanningCalendar.Working(periods, days, Jerusalem);

        Assert.Equal(2, working.Count);
        Assert.All(working, w => Assert.Equal(DayOfWeek.Sunday, TimeZoneInfo.ConvertTime(w.Start, Jerusalem).DayOfWeek));
    }

    [Fact]
    public void Days_are_bounded_by_local_midnight_across_a_dst_change()
    {
        // Malta leaves summer time on 25 October 2026: that day has 25 hours.
        var days = PlanningCalendar.Days(new DateOnly(2026, 10, 25), 2, Malta);

        Assert.Equal(TimeSpan.FromHours(25), days[0].End - days[0].Start);
        Assert.Equal(TimeSpan.FromHours(24), days[1].End - days[1].Start);
        Assert.Equal(days[0].End, days[1].Start);
    }

    [Fact]
    public void A_time_skipped_by_dst_moves_forward()
    {
        // 29 March 2026 02:30 doesn't exist in Malta.
        var at = PlanningCalendar.At(new DateOnly(2026, 3, 29), new TimeOnly(2, 30), Malta);

        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero), at);
    }

    [Fact]
    public void Constants_expand_to_their_days_and_window()
    {
        var days = PlanningCalendar.Days(new DateOnly(2026, 11, 30), 5, Jerusalem);
        var working = PlanningCalendar.Working(WorkingPeriod.DefaultWeek(), days, Jerusalem);
        var pickup = new Constant { Name = "School pickup", Days = [DayOfWeek.Tuesday, DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(15, 30), WindowEnd = new(16, 15) };
        var lunch = new Constant { Name = "Lunch", Days = [.. Enum.GetValues<DayOfWeek>()], DurationMinutes = 45 };

        var windows = PlanningCalendar.Constants([pickup, lunch], days, working, Jerusalem);

        Assert.Equal(2, windows.Count(w => w.ConstantId == pickup.Id));
        Assert.Equal(5, windows.Count(w => w.ConstantId == lunch.Id));
        var lunchMonday = windows.First(w => w.ConstantId == lunch.Id);
        Assert.Equal(working[0], new Interval(lunchMonday.WindowStart, lunchMonday.WindowEnd));
    }

    [Fact]
    public void A_skipped_day_keeps_no_room_for_that_constant()
    {
        var days = PlanningCalendar.Days(new DateOnly(2026, 11, 30), 5, Jerusalem);
        var working = PlanningCalendar.Working(WorkingPeriod.DefaultWeek(), days, Jerusalem);
        var lunch = new Constant { Name = "Lunch", Days = [.. Enum.GetValues<DayOfWeek>()], DurationMinutes = 45, SkippedOn = new DateOnly(2026, 12, 1) };

        var windows = PlanningCalendar.Constants([lunch], days, working, Jerusalem);

        Assert.Equal(4, windows.Count);
        Assert.DoesNotContain(windows, w => w.WindowStart >= days[1].Start && w.WindowStart < days[1].End);
    }
}
