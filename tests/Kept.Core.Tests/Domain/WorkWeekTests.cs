using Kept.Core.Organisations;
using Kept.Core.People;

namespace Kept.Core.Tests.Domain;

/// <summary>Working weeks: the usual one where the company is, and a week's days in the order it runs.</summary>
public sealed class WorkWeekTests
{
    private static readonly DayOfWeek[] SundayToThursday = [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday];
    private static readonly DayOfWeek[] MondayToFriday = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    [Fact]
    public void The_company_week_starts_on_its_first_working_day_unless_an_admin_picks_another()
    {
        Assert.Equal(DayOfWeek.Sunday, new Organisation { Name = "Halden", TimeZone = "Asia/Jerusalem", DefaultLanguage = "he" }.FirstDay());
        Assert.Equal(DayOfWeek.Monday, new Organisation { Name = "Halden", TimeZone = "Europe/Malta", DefaultLanguage = "en" }.FirstDay());
        Assert.Equal(DayOfWeek.Monday, new Organisation { Name = "Halden", TimeZone = "Asia/Jerusalem", DefaultLanguage = "he", WeekStartsOn = DayOfWeek.Monday }.FirstDay());
    }

    [Fact]
    public void The_default_week_follows_the_time_zone()
    {
        Assert.Equal(SundayToThursday, WorkingPeriod.OrderedDays(WorkingPeriod.DefaultWeek("Asia/Jerusalem")));
        Assert.Equal(MondayToFriday, WorkingPeriod.OrderedDays(WorkingPeriod.DefaultWeek("Europe/Malta")));
        Assert.Equal(MondayToFriday, WorkingPeriod.OrderedDays(WorkingPeriod.DefaultWeek((string?)null)));
        Assert.All(WorkingPeriod.DefaultWeek("Asia/Jerusalem"), p => Assert.Equal((new TimeOnly(9, 0), new TimeOnly(17, 0)), (p.Start, p.End)));
    }

    [Fact]
    public void A_company_week_never_set_follows_its_time_zone_and_a_set_one_stays()
    {
        var israel = new Organisation { Name = "Halden", TimeZone = "Asia/Jerusalem", DefaultLanguage = "he" };
        Assert.Equal(SundayToThursday, WorkingPeriod.OrderedDays(israel.Week()));

        israel.BusinessHours = [.. MondayToFriday.Select(d => new WorkingPeriod { Day = d, Start = new TimeOnly(8, 0), End = new TimeOnly(16, 0) })];
        Assert.Equal(MondayToFriday, WorkingPeriod.OrderedDays(israel.Week()));
    }

    [Fact]
    public void Days_run_from_the_day_after_the_longest_break()
    {
        Assert.Equal(SundayToThursday, WorkingPeriod.OrderedDays([DayOfWeek.Thursday, DayOfWeek.Sunday, DayOfWeek.Tuesday, DayOfWeek.Monday, DayOfWeek.Wednesday]));
        Assert.Equal([DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday],
            WorkingPeriod.OrderedDays([DayOfWeek.Saturday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]));
        Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday], WorkingPeriod.OrderedDays([DayOfWeek.Monday, DayOfWeek.Saturday, DayOfWeek.Sunday]));
        Assert.Empty(WorkingPeriod.OrderedDays(Array.Empty<DayOfWeek>()));
        Assert.Equal(DayOfWeek.Monday, WorkingPeriod.OrderedDays(Enum.GetValues<DayOfWeek>())[0]);
    }
}
