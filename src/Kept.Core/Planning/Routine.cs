using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// Work that comes back every month or week with a due day ("issue invoices to all clients by the 3rd"). Each cycle
/// Kept creates one real task for it, with that deadline and effort, a set number of days before the due day; the
/// task is planned, done, moved or missed like any other. Unlike <see cref="RecurringWork"/> (a time budget the
/// planner reserves), a routine has a due date, so anyone can see whether this cycle's work got done.
/// <para>A manager may give one to someone they manage: that person accepts it once, and from then on each cycle's
/// task goes straight into their plan. Whoever created it, the owner's managers and admins edit, pause or stop it; the
/// owner of one someone else gave them can't.</para>
/// </summary>
public sealed class Routine : IOrgScoped
{
    public const int MaxTitleLength = 300;
    public const int MaxNotesLength = 2000;
    public const int MaxMonthlyLeadDays = 27;
    public const int MaxWeeklyLeadDays = 6;

    /// <summary>A bare due date means the end of that day's work, as everywhere else in Kept.</summary>
    public static readonly TimeOnly DueTime = new(17, 0);

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }

    /// <summary>Who does it each cycle.</summary>
    public Guid OwnerId { get; init; }

    /// <summary>Who set it up: the owner, or their manager.</summary>
    public Guid CreatedById { get; init; }

    public required string Title { get; set; }
    public string? Notes { get; set; }

    public Cadence Cadence { get; set; } = Cadence.Monthly;

    /// <summary>Monthly: due on this day of the month, 1–31; days past the month's end fall on its last day.</summary>
    public int? DayOfMonth { get; set; }

    /// <summary>Weekly: due on this weekday.</summary>
    public DayOfWeek? Weekday { get; set; }

    /// <summary>The cycle's task appears this many days before its due day (0: on the day).</summary>
    public int LeadDays { get; set; }

    /// <summary>The estimate of whoever set it up.</summary>
    public int EffortMinutes { get; set; }

    /// <summary>The owner's own estimate, given when they accepted it. Wins over <see cref="EffortMinutes"/>.</summary>
    public int? OwnerEffortMinutes { get; set; }

    public RoutineState State { get; set; }

    /// <summary>When the owner accepted it (or created it themselves).</summary>
    public DateTimeOffset? AcceptedAt { get; set; }

    /// <summary>SHA-256 (hex) of the single-use token behind the push's Accept button; set when that push is sent.</summary>
    public string? AcceptTokenHash { get; set; }

    /// <summary>Until when the push's Accept button works; cleared once used or once the routine is answered.</summary>
    public DateTimeOffset? AcceptTokenExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Made by someone else for the owner: it waits for the owner to accept it once.</summary>
    public bool FromSomeoneElse => CreatedById != OwnerId;

    /// <summary>The nominal due day (the 3rd, the Friday) of the cycle on or after <paramref name="from"/>, before any move to a working day.</summary>
    public DateOnly NextDue(DateOnly from) => RoutineCycles.NextDue(Cadence, DayOfMonth, Weekday, from);

    /// <summary>The first cycle whose actual due day, moved onto the owner's <paramref name="workDays"/>, is on or after <paramref name="from"/>.</summary>
    public RoutineCycle NextCycle(DateOnly from, IReadOnlyCollection<DayOfWeek> workDays) => RoutineCycles.Next(Cadence, DayOfMonth, Weekday, workDays, from);

    /// <summary>
    /// The cycles whose task should exist on <paramref name="today"/>: those not yet due whose task has appeared (lead
    /// days counted back from the actual due day). Usually none or one. A cycle whose due day has passed is never created late.
    /// </summary>
    public IReadOnlyList<RoutineCycle> OpenCycles(DateOnly today, IReadOnlyCollection<DayOfWeek> workDays) =>
        RoutineCycles.Open(Cadence, DayOfMonth, Weekday, LeadDays, workDays, today);
}

public enum RoutineState
{
    /// <summary>A manager gave it; the owner hasn't accepted it yet. No tasks are made.</summary>
    Proposed = 0,
    Active = 1,
    Paused = 2,
    Stopped = 3,

    /// <summary>The owner said no; it goes back to whoever set it up.</summary>
    Declined = 4,
}

/// <param name="Cycle">The nominal due day: which cycle this is (the January one), and the task's identity, so a move never duplicates or skips a cycle.</param>
/// <param name="Due">The day it is actually due: the nominal day, or the owner's next working day when that isn't one.</param>
public readonly record struct RoutineCycle(DateOnly Cycle, DateOnly Due)
{
    /// <summary>The day its task appears: lead days before the actual due day, so a move keeps the full lead time.</summary>
    public DateOnly Appears(int leadDays) => Due.AddDays(-leadDays);
}

/// <summary>Due days and cycles, in calendar dates (the owner's own time zone is applied by the caller).</summary>
public static class RoutineCycles
{
    /// <summary>The longest a due day can move: to the next working day, at most six days on.</summary>
    private const int MaxShift = 6;

    /// <summary><paramref name="date"/>, or the next of <paramref name="workDays"/> after it (any day when there are none).</summary>
    public static DateOnly OnWorkingDay(DateOnly date, IReadOnlyCollection<DayOfWeek> workDays)
    {
        if (workDays.Count == 0)
        {
            return date;
        }

        while (!workDays.Contains(date.DayOfWeek))
        {
            date = date.AddDays(1);
        }

        return date;
    }

    public static RoutineCycle Next(Cadence cadence, int? dayOfMonth, DayOfWeek? weekday, IReadOnlyCollection<DayOfWeek> workDays, DateOnly from)
    {
        // A cycle due a few days back may have moved to today or later (the 31st, a Friday, moved to Sunday the 2nd).
        var nominal = NextDue(cadence, dayOfMonth, weekday, from.AddDays(-MaxShift));
        while (true)
        {
            var due = OnWorkingDay(nominal, workDays);
            if (due >= from)
            {
                return new RoutineCycle(nominal, due);
            }

            nominal = NextDue(cadence, dayOfMonth, weekday, nominal.AddDays(1));
        }
    }

    public static IReadOnlyList<RoutineCycle> Open(Cadence cadence, int? dayOfMonth, DayOfWeek? weekday, int leadDays, IReadOnlyCollection<DayOfWeek> workDays, DateOnly today)
    {
        var open = new List<RoutineCycle>();
        var cycle = Next(cadence, dayOfMonth, weekday, workDays, today);
        // A moved cycle and a long lead can overlap the next one: both are open then.
        while (cycle.Appears(leadDays) <= today && open.Count < 3)
        {
            open.Add(cycle);
            cycle = Next(cadence, dayOfMonth, weekday, workDays, cycle.Due.AddDays(1));
        }

        return open;
    }

    /// <summary>Day <paramref name="day"/> of the month, or its last day when the month is shorter (the 31st in February is the 28th or 29th).</summary>
    public static DateOnly DueInMonth(int year, int month, int day) => new(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));

    public static DateOnly NextDue(Cadence cadence, int? dayOfMonth, DayOfWeek? weekday, DateOnly from)
    {
        if (cadence == Cadence.Weekly)
        {
            var target = weekday ?? throw new InvalidOperationException("A weekly routine needs a weekday.");
            return from.AddDays(((int)target - (int)from.DayOfWeek + 7) % 7);
        }

        var day = dayOfMonth ?? throw new InvalidOperationException("A monthly routine needs a day of the month.");
        var thisMonth = DueInMonth(from.Year, from.Month, day);
        if (thisMonth >= from)
        {
            return thisMonth;
        }

        var next = from.AddMonths(1);
        return DueInMonth(next.Year, next.Month, day);
    }
}
