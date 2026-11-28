using Kept.Core.Calendar;
using Kept.Core.People;
using Kept.Core.Scheduling;

namespace Kept.Core.Load;

/// <summary>A calendar event as load sees it: meetings are work, leave and holidays take time out of the week.</summary>
public readonly record struct LoadEvent(DateTimeOffset Start, DateTimeOffset End, CalendarEventKind Kind)
{
    public Interval At => new(Start, End);
}

/// <summary>Everything load needs for one person over some days. Only intervals and minutes: no titles, no constant names.</summary>
public sealed record LoadInput
{
    public required IReadOnlyList<PlanDay> Days { get; init; }

    /// <summary>Working time over the days (<see cref="PlanningCalendar.Working"/>).</summary>
    public required IReadOnlyList<Interval> Working { get; init; }

    /// <summary>Room kept for constants (<see cref="PlanningCalendar.Constants"/>): it comes off available time, never counts as work.</summary>
    public IReadOnlyList<ConstantWindow> Constants { get; init; } = [];

    public IReadOnlyList<LoadEvent> Events { get; init; } = [];

    /// <summary>Planned blocks (ScheduledBlocks). Past ones count as worked, as in planning.</summary>
    public IReadOnlyList<Interval> Blocks { get; init; } = [];

    /// <summary>Time entries; an entry still running ends at <see cref="Now"/>.</summary>
    public IReadOnlyList<(DateTimeOffset Start, DateTimeOffset? End)> TimeEntries { get; init; } = [];

    public required DateTimeOffset Now { get; init; }
}

public sealed record DayLoad(DateOnly Date, int WorkingMinutes, int OffMinutes, int ConstantMinutes, int AvailableMinutes, int WorkMinutes)
{
    /// <summary>Work ÷ available, rounded; null when nothing was available (a day off).</summary>
    public int? Percent => LoadCalculator.Percent(WorkMinutes, AvailableMinutes);

    /// <summary>No working time left once leave is taken out.</summary>
    public bool Off => WorkingMinutes - OffMinutes <= 0;
}

public sealed record WeekLoad(DateOnly WeekStart, IReadOnlyList<DayLoad> Days)
{
    public int AvailableMinutes => Days.Sum(d => d.AvailableMinutes);
    public int WorkMinutes => Days.Sum(d => d.WorkMinutes);
    public int ConstantMinutes => Days.Sum(d => d.ConstantMinutes);
    public int? Percent => LoadCalculator.Percent(WorkMinutes, AvailableMinutes);
}

public enum LoadStatus
{
    /// <summary>No range set anywhere, or nothing available to measure.</summary>
    Unknown = 0,
    Under = 1,
    InRange = 2,
    Over = 3,
}

/// <summary>Where someone stands against their range, and for how many weeks running. Flagged only from two weeks.</summary>
public sealed record LoadStanding(LoadStatus Status, int Weeks)
{
    public const int FlagAfterWeeks = 2;
    public bool Flagged => Status is LoadStatus.Under or LoadStatus.Over && Weeks >= FlagAfterWeeks;
}

/// <summary>
/// Load = work time (meetings, planned blocks, time entries) ÷ available time (working hours minus leave and
/// constants). Personal time is never counted against anyone: constants only shrink the denominator.
/// Pure, so it is table-tested; the team endpoints feed it from ScheduledBlocks, CalendarEvents and TimeEntries.
/// </summary>
public static class LoadCalculator
{
    public static int? Percent(int work, int available) => available <= 0 ? null : (int)Math.Round(work * 100.0 / available, MidpointRounding.AwayFromZero);

    public static WeekLoad Week(DateOnly weekStart, LoadInput input) => new(weekStart, Days(input));

    public static List<DayLoad> Days(LoadInput input)
    {
        var off = IntervalMath.Normalise(input.Events.Where(e => e.Kind != CalendarEventKind.Meeting).Select(e => e.At));
        var work = IntervalMath.Normalise(
            input.Events.Where(e => e.Kind == CalendarEventKind.Meeting).Select(e => e.At)
                .Concat(input.Blocks)
                .Concat(input.TimeEntries.Select(t => new Interval(t.Start, t.End ?? (input.Now > t.Start ? input.Now : t.Start)))));

        var result = new List<DayLoad>();
        foreach (var day in input.Days)
        {
            var bounds = new[] { day.Bounds };
            var working = IntervalMath.Intersect(input.Working, bounds);
            var offWorking = IntervalMath.Intersect(working, off);
            var open = IntervalMath.Subtract(working, off);

            // Room kept for each constant that day: its duration, at most what its window leaves once leave is out.
            var constants = input.Constants
                .Where(c => c.WindowStart < day.End && c.WindowEnd > day.Start)
                .Sum(c => Math.Min(c.DurationMinutes, IntervalMath.TotalMinutes(IntervalMath.Intersect(open, [new Interval(c.WindowStart, c.WindowEnd)]))));

            var workingMinutes = IntervalMath.TotalMinutes(working);
            var offMinutes = IntervalMath.TotalMinutes(offWorking);
            var available = Math.Max(0, workingMinutes - offMinutes - constants);
            // Work counts wherever it happens in the day, overtime included, but never during leave.
            var worked = IntervalMath.TotalMinutes(IntervalMath.Subtract(IntervalMath.Intersect(work, bounds), off));
            result.Add(new DayLoad(day.Date, workingMinutes, offMinutes, constants, available, worked));
        }

        return result;
    }

    public static LoadStatus Classify(int? percent, LoadRange? range) =>
        percent is not { } p || range is null ? LoadStatus.Unknown
        : p < range.MinPercent ? LoadStatus.Under
        : p > range.MaxPercent ? LoadStatus.Over
        : LoadStatus.InRange;

    /// <summary>A week with no recorded work at all is no data (before someone started using Kept, or a week off), not "under".</summary>
    public static LoadStatus Classify(WeekLoad week, LoadRange? range) => week.WorkMinutes == 0 ? LoadStatus.Unknown : Classify(week.Percent, range);

    /// <summary>The current standing and how many consecutive weeks (newest first) share it.</summary>
    public static LoadStanding Standing(IReadOnlyList<LoadStatus> newestFirst)
    {
        if (newestFirst.Count == 0)
        {
            return new LoadStanding(LoadStatus.Unknown, 0);
        }

        var status = newestFirst[0];
        var weeks = newestFirst.TakeWhile(s => s == status).Count();
        return new LoadStanding(status, weeks);
    }
}
