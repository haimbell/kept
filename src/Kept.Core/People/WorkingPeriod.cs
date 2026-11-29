namespace Kept.Core.People;

/// <summary>One stretch of working time on a weekday, in the person's own time zone, e.g. Monday 09:00–17:30.</summary>
public sealed class WorkingPeriod
{
    public DayOfWeek Day { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }

    private static readonly DayOfWeek[] MondayToFriday = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    /// <summary>
    /// Time zones whose usual weekend isn't Saturday and Sunday. Most are Friday and Saturday, so the week runs Sunday
    /// to Thursday. The same list as the setup wizard's first guess (web/src/lib/setupWizard.ts).
    /// </summary>
    private static readonly Dictionary<string, DayOfWeek[]> ZoneWeekends = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Asia/Jerusalem"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Tel_Aviv"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Gaza"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Hebron"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Riyadh"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Kuwait"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Qatar"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Bahrain"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Muscat"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Aden"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Baghdad"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Amman"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Damascus"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Asia/Dhaka"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Africa/Cairo"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Africa/Tripoli"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Africa/Khartoum"] = [DayOfWeek.Friday, DayOfWeek.Saturday], ["Africa/Algiers"] = [DayOfWeek.Friday, DayOfWeek.Saturday],
        ["Asia/Tehran"] = [DayOfWeek.Friday], ["Asia/Kabul"] = [DayOfWeek.Thursday, DayOfWeek.Friday],
    };

    /// <summary>Sunday to Thursday or Monday to Friday is the person's call; the default is Monday to Friday, 9 to 17.</summary>
    public static List<WorkingPeriod> DefaultWeek() => Week(MondayToFriday);

    /// <summary>The usual working week where <paramref name="timeZone"/> is, 9 to 17: Asia/Jerusalem → Sunday to Thursday, else Monday to Friday.</summary>
    public static List<WorkingPeriod> DefaultWeek(string? timeZone) =>
        timeZone is not null && ZoneWeekends.TryGetValue(timeZone, out var weekend)
            ? Week(Enum.GetValues<DayOfWeek>().Where(d => !weekend.Contains(d)))
            : DefaultWeek();

    /// <summary>Exactly Kept's Monday-to-Friday, 9-to-17 default: nobody has chosen these hours.</summary>
    public static bool IsDefault(IReadOnlyCollection<WorkingPeriod> periods)
    {
        var distinct = periods.Select(p => (p.Day, p.Start, p.End)).Distinct().ToList();
        return distinct.Count == MondayToFriday.Length
               && MondayToFriday.All(d => distinct.Contains((d, new TimeOnly(9, 0), new TimeOnly(17, 0))));
    }

    /// <summary>
    /// The distinct working days in the order the week runs: from the day after the longest break (Sunday to Thursday
    /// starts on Sunday, Monday to Friday on Monday, Tuesday to Saturday on Tuesday).
    /// </summary>
    public static List<DayOfWeek> OrderedDays(IEnumerable<WorkingPeriod> periods) => OrderedDays(periods.Select(p => p.Day));

    /// <inheritdoc cref="OrderedDays(IEnumerable{WorkingPeriod})"/>
    public static List<DayOfWeek> OrderedDays(IEnumerable<DayOfWeek> days)
    {
        var set = days.Distinct().OrderBy(d => d).ToList();
        if (set.Count is 0 or 7)
        {
            return set.Count == 7 ? [.. Enum.GetValues<DayOfWeek>().Select(d => (DayOfWeek)(((int)d + 1) % 7))] : set;
        }

        // The first day of the week is the working day with the longest run of days off before it.
        var start = set.OrderByDescending(d => Enumerable.Range(1, 7).TakeWhile(back => !set.Contains((DayOfWeek)(((int)d - back + 7) % 7))).Count())
            .ThenBy(d => ((int)d + 6) % 7).First();
        return [.. set.OrderBy(d => ((int)d - (int)start + 7) % 7)];
    }

    private static List<WorkingPeriod> Week(IEnumerable<DayOfWeek> days) =>
        [.. days.Select(d => new WorkingPeriod { Day = d, Start = new TimeOnly(9, 0), End = new TimeOnly(17, 0) })];
}
