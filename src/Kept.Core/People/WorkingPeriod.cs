namespace Kept.Core.People;

/// <summary>One stretch of working time on a weekday, in the person's own time zone, e.g. Monday 09:00–17:30.</summary>
public sealed class WorkingPeriod
{
    public DayOfWeek Day { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }

    /// <summary>Sunday to Thursday or Monday to Friday is the person's call; the default is Monday to Friday, 9 to 17.</summary>
    public static List<WorkingPeriod> DefaultWeek() =>
        [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
            .Select(d => new WorkingPeriod { Day = d, Start = new TimeOnly(9, 0), End = new TimeOnly(17, 0) })];
}
