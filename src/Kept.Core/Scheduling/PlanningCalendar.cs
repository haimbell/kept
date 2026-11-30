using Kept.Core.People;

namespace Kept.Core.Scheduling;

/// <summary>Turns weekly schedules and constants into concrete instants in a person's time zone.</summary>
public static class PlanningCalendar
{
    /// <summary>The <paramref name="first"/> day on or before <paramref name="date"/>: the start of the planning week.</summary>
    public static DateOnly WeekStart(DateOnly date, DayOfWeek first) => date.AddDays(-(((int)date.DayOfWeek - (int)first + 7) % 7));

    /// <summary>Local days from <paramref name="first"/>, each bounded by local midnights (DST-safe).</summary>
    public static List<PlanDay> Days(DateOnly first, int count, TimeZoneInfo zone) =>
        [.. Enumerable.Range(0, count).Select(i =>
        {
            var date = first.AddDays(i);
            return new PlanDay(date, At(date, TimeOnly.MinValue, zone), At(date.AddDays(1), TimeOnly.MinValue, zone));
        })];

    /// <summary>The instant a local date and time happens in <paramref name="zone"/>. A time skipped by DST moves forward.</summary>
    public static DateTimeOffset At(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The working intervals of a weekly schedule over some days.</summary>
    public static List<Interval> Working(IEnumerable<WorkingPeriod> periods, IEnumerable<PlanDay> days, TimeZoneInfo zone)
    {
        var list = periods.ToList();
        var result = new List<Interval>();
        foreach (var day in days)
        {
            foreach (var p in list.Where(p => p.Day == day.Date.DayOfWeek && p.End > p.Start).OrderBy(p => p.Start))
            {
                result.Add(new Interval(At(day.Date, p.Start, zone), At(day.Date, p.End, zone)));
            }
        }

        return IntervalMath.Normalise(result);
    }

    /// <summary>
    /// The room to keep for each constant on each day it applies. Without a window, the window is that day's
    /// working time. A day the constant is skipped on (<see cref="Constant.SkippedOn"/>) keeps no room; a day it was
    /// moved on (<see cref="Constant.Overrides"/>) keeps exactly the room it was moved to.
    /// </summary>
    public static List<ConstantWindow> Constants(IEnumerable<Constant> constants, IEnumerable<PlanDay> days, IReadOnlyList<Interval> working, TimeZoneInfo zone)
    {
        var dayList = days.ToList();
        var result = new List<ConstantWindow>();
        foreach (var c in constants.Where(c => c.DurationMinutes > 0).OrderBy(c => c.Id))
        {
            foreach (var day in dayList.Where(d => c.Days.Contains(d.Date.DayOfWeek) && d.Date != c.SkippedOn))
            {
                if (c.OverrideOn(day.Date) is { DurationMinutes: > 0 } moved)
                {
                    var from = At(day.Date, moved.Start, zone);
                    result.Add(new ConstantWindow(c.Id, from, from.AddMinutes(moved.DurationMinutes), moved.DurationMinutes));
                    continue;
                }

                if (c.WindowStart is { } ws && c.WindowEnd is { } we && we > ws)
                {
                    result.Add(new ConstantWindow(c.Id, At(day.Date, ws, zone), At(day.Date, we, zone), c.DurationMinutes));
                    continue;
                }

                var today = working.Where(w => w.Start >= day.Start && w.Start < day.End).ToList();
                if (today.Count > 0)
                {
                    result.Add(new ConstantWindow(c.Id, today.Min(w => w.Start), today.Max(w => w.End), c.DurationMinutes));
                }
            }
        }

        return result;
    }
}
