using Kept.Core.People;
using Kept.Core.Policies;

namespace Kept.Core.Tests.Policies;

/// <summary>Response clocks on working time: evenings, weekends, split days, other weeks and DST.</summary>
public sealed class WorkingClockTests
{
    private static readonly TimeZoneInfo Malta = TimeZoneInfo.FindSystemTimeZoneById("Europe/Malta");
    private static readonly List<WorkingPeriod> NineToFive = WorkingPeriod.DefaultWeek();

    /// <summary>A local time in Malta; December 2026 is UTC+1. Thursday 3 December 2026.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm));

    public static TheoryData<int, string, int, int, string> Cases => new()
    {
        // event day, time, working minutes → due day, time
        { 3, "10:00", 60, 3, "11:00" },          // inside the day
        { 3, "16:30", 60, 4, "09:30" },          // runs past 17:00 into Friday morning
        { 3, "16:00", 60, 3, "17:00" },          // used up exactly at the end of the day: due 17:00
        { 4, "16:00", 240, 7, "12:00" },         // Friday 16:00 + 4 h: Monday 12:00 (the Adèle case over a weekend)
        { 5, "10:00", 60, 7, "10:00" },          // Saturday: the clock starts Monday 09:00
        { 6, "23:30", 30, 7, "09:30" },          // Sunday night
        { 3, "20:00", 60, 4, "10:00" },          // evening: starts next morning
        { 3, "07:00", 30, 3, "09:30" },          // before the day starts
        { 3, "10:00", 24 * 60, 8, "10:00" },     // signup: 24 working hours = 3 working days, Thu 10:00 → Tue 10:00
        { 4, "12:00", 5 * 8 * 60, 11, "12:00" }, // a full working week later
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Adds_working_time(int day, string at, int minutes, int dueDay, string dueAt) =>
        Assert.Equal(L(dueDay, dueAt), WorkingClock.Add(L(day, at), minutes, NineToFive, Malta));

    [Fact]
    public void A_split_day_skips_the_gap()
    {
        List<WorkingPeriod> split =
        [
            new() { Day = DayOfWeek.Thursday, Start = new(9, 0), End = new(12, 0) },
            new() { Day = DayOfWeek.Thursday, Start = new(16, 0), End = new(20, 0) },
        ];

        Assert.Equal(L(3, "17:00"), WorkingClock.Add(L(3, "11:00"), 120, split, Malta));
        // Next Thursday: the only working day in the week.
        Assert.Equal(L(10, "10:00"), WorkingClock.Add(L(3, "19:00"), 120, split, Malta));
    }

    [Fact]
    public void Sunday_to_Thursday_weeks_work_on_Sunday()
    {
        var week = new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday }
            .Select(d => new WorkingPeriod { Day = d, Start = new(9, 0), End = new(17, 0) }).ToList();

        Assert.Equal(L(6, "11:00"), WorkingClock.Add(L(4, "15:00"), 120, week, Malta));
    }

    [Fact]
    public void Crosses_the_spring_clock_change()
    {
        // Friday 27 March 2026, 16:00 CET; Malta moves to CEST (UTC+2) on Sunday 29 March.
        var friday = new DateTimeOffset(2026, 3, 27, 16, 0, 0, TimeSpan.FromHours(1));
        var due = WorkingClock.Add(friday, 120, NineToFive, Malta);
        Assert.Equal(new DateTimeOffset(2026, 3, 30, 10, 0, 0, TimeSpan.FromHours(2)), due);
    }

    [Fact]
    public void Measures_working_minutes_between_two_instants()
    {
        Assert.Equal(60, WorkingClock.MinutesBetween(L(4, "16:00"), L(7, "09:00"), NineToFive, Malta));
        Assert.Equal(0, WorkingClock.MinutesBetween(L(5, "09:00"), L(6, "18:00"), NineToFive, Malta));
        Assert.Equal(0, WorkingClock.MinutesBetween(L(7, "10:00"), L(7, "09:00"), NineToFive, Malta));
        Assert.Equal(8 * 60 + 30, WorkingClock.MinutesBetween(L(3, "16:30"), L(4, "23:00"), NineToFive, Malta));
    }

    [Fact]
    public void Adding_then_measuring_round_trips()
    {
        var start = L(4, "13:17");
        var due = WorkingClock.Add(start, 999, NineToFive, Malta);
        Assert.Equal(999, WorkingClock.MinutesBetween(start, due, NineToFive, Malta));
    }

    [Fact]
    public void A_schedule_without_working_time_runs_on_the_wall_clock()
    {
        Assert.Equal(L(5, "11:00"), WorkingClock.Add(L(5, "10:00"), 60, [], Malta));
        Assert.True(WorkingClock.IsWorking(L(5, "03:00"), [], Malta));
        Assert.False(WorkingClock.IsWorking(L(5, "10:00"), NineToFive, Malta));
        Assert.True(WorkingClock.IsWorking(L(4, "10:00"), NineToFive, Malta));
    }
}
