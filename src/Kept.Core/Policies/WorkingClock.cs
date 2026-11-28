using Kept.Core.People;
using Kept.Core.Scheduling;

namespace Kept.Core.Policies;

/// <summary>
/// Response clocks run on working time: the owner's own working days and hours, or the company's business hours.
/// "Reply within 4 working hours" from Friday 16:00 on a Monday–Friday 9–17 week is due Monday 12:00.
/// </summary>
public static class WorkingClock
{
    /// <summary>How far ahead a clock looks for working time before giving up (a schedule with no working days).</summary>
    private const int HorizonDays = 400;

    /// <summary>
    /// The instant at which <paramref name="minutes"/> of working time have passed since <paramref name="start"/>.
    /// An event outside working time starts the clock at the next working period. A target that is used up
    /// exactly at the end of a period is due then (17:00), not at the next morning's start.
    /// </summary>
    public static DateTimeOffset Add(DateTimeOffset start, int minutes, IReadOnlyCollection<WorkingPeriod> periods, TimeZoneInfo zone)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minutes);
        if (minutes == 0 || !HasWorkingTime(periods))
        {
            return start.AddMinutes(minutes).ToUniversalTime();
        }

        var left = TimeSpan.FromMinutes(minutes);
        foreach (var period in Periods(start, periods, zone))
        {
            var from = period.Start > start ? period.Start : start;
            if (period.End <= from)
            {
                continue;
            }

            var room = period.End - from;
            if (room >= left)
            {
                return (from + left).ToUniversalTime();
            }

            left -= room;
        }

        throw new InvalidOperationException("No working time within the clock's horizon.");
    }

    /// <summary>Working minutes between two instants (zero when <paramref name="to"/> is not after <paramref name="from"/>).</summary>
    public static int MinutesBetween(DateTimeOffset from, DateTimeOffset to, IReadOnlyCollection<WorkingPeriod> periods, TimeZoneInfo zone)
    {
        if (to <= from)
        {
            return 0;
        }

        if (!HasWorkingTime(periods))
        {
            return (int)(to - from).TotalMinutes;
        }

        var total = TimeSpan.Zero;
        foreach (var period in Periods(from, periods, zone))
        {
            if (period.Start >= to)
            {
                break;
            }

            var overlap = new Interval(from, to).Intersect(period);
            if (overlap is { } o)
            {
                total += o.Length;
            }
        }

        return (int)total.TotalMinutes;
    }

    /// <summary>Whether <paramref name="at"/> falls inside working time.</summary>
    public static bool IsWorking(DateTimeOffset at, IReadOnlyCollection<WorkingPeriod> periods, TimeZoneInfo zone) =>
        !HasWorkingTime(periods) || Periods(at, periods, zone).TakeWhile(p => p.Start <= at).Any(p => p.Contains(at));

    private static bool HasWorkingTime(IReadOnlyCollection<WorkingPeriod> periods) => periods.Any(p => p.End > p.Start);

    /// <summary>Working periods in order, from the local day before <paramref name="from"/> (a period may start before it).</summary>
    private static IEnumerable<Interval> Periods(DateTimeOffset from, IReadOnlyCollection<WorkingPeriod> periods, TimeZoneInfo zone)
    {
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime).AddDays(-1);
        for (var week = 0; week * 7 < HorizonDays; week++)
        {
            var days = PlanningCalendar.Days(first.AddDays(week * 7), 7, zone);
            foreach (var period in PlanningCalendar.Working(periods, days, zone))
            {
                if (period.End > from)
                {
                    yield return period;
                }
            }
        }
    }
}
