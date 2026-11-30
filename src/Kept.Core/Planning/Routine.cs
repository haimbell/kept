using Kept.Core.Organisations;

namespace Kept.Core.Planning;

/// <summary>
/// Work that comes back every month or week with a due day ("issue invoices to all clients by the 3rd"). Each cycle
/// Kept creates one real task for it, with that deadline and effort, a set number of days before the due day; the
/// task is planned, done, moved or missed like any other. Unlike <see cref="RecurringWork"/> (a time budget the
/// planner reserves), a routine has a due date, so anyone can see whether this cycle's work got done.
/// <para>A manager may give one to someone they manage: that person accepts it once, and from then on each cycle's
/// task goes straight into their plan. Only whoever created it edits, pauses or stops it.</para>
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

    /// <summary>Who set it up: the owner, or their manager. Only they change it.</summary>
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

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Made by someone else for the owner: it waits for the owner to accept it once.</summary>
    public bool FromSomeoneElse => CreatedById != OwnerId;

    /// <summary>The due day of the cycle on or after <paramref name="from"/>.</summary>
    public DateOnly NextDue(DateOnly from) => RoutineCycles.NextDue(Cadence, DayOfMonth, Weekday, from);

    /// <summary>
    /// The cycle whose task should exist on <paramref name="today"/>: the next due day, once today is within its lead
    /// days. Null before that. A cycle whose due day has passed is never created late.
    /// </summary>
    public DateOnly? OpenCycle(DateOnly today) => RoutineCycles.OpenCycle(Cadence, DayOfMonth, Weekday, LeadDays, today);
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

/// <summary>Due days and cycles, in calendar dates (the owner's own time zone is applied by the caller).</summary>
public static class RoutineCycles
{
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

    public static DateOnly? OpenCycle(Cadence cadence, int? dayOfMonth, DayOfWeek? weekday, int leadDays, DateOnly today)
    {
        var due = NextDue(cadence, dayOfMonth, weekday, today);
        return due.AddDays(-leadDays) <= today ? due : null;
    }

    /// <summary>The day the task of the cycle due on <paramref name="due"/> appears.</summary>
    public static DateOnly Appears(DateOnly due, int leadDays) => due.AddDays(-leadDays);
}
