using Kept.Core.Planning;

namespace Kept.Core.Tests.Planning;

/// <summary>Routine cycles: due days through short months and weeks, and the day each cycle's task appears.</summary>
public sealed class RoutineCycleTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static readonly DayOfWeek[] Every = Enum.GetValues<DayOfWeek>();
    private static readonly DayOfWeek[] SundayToThursday = [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday];
    private static readonly DayOfWeek[] MondayToFriday = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    /// <summary>The nominal due day of the one cycle open on <paramref name="today"/> any day of the week, or null.</summary>
    private static DateOnly? Open(Routine r, DateOnly today) => r.OpenCycles(today, Every) is [var only] ? only.Cycle : null;

    private static Routine Monthly(int day, int lead = 3) => new() { Title = "Invoices", Cadence = Cadence.Monthly, DayOfMonth = day, LeadDays = lead };

    private static Routine Weekly(DayOfWeek day, int lead = 1) => new() { Title = "Pipeline report", Cadence = Cadence.Weekly, Weekday = day, LeadDays = lead };

    [Fact]
    public void A_day_past_the_months_end_falls_on_its_last_day()
    {
        var thirtyFirst = Monthly(31);
        Assert.Equal(D(2027, 1, 31), thirtyFirst.NextDue(D(2027, 1, 5)));
        Assert.Equal(D(2027, 2, 28), thirtyFirst.NextDue(D(2027, 2, 1)));
        Assert.Equal(D(2028, 2, 29), thirtyFirst.NextDue(D(2028, 2, 1))); // a leap year
        Assert.Equal(D(2027, 4, 30), thirtyFirst.NextDue(D(2027, 4, 1)));
        Assert.Equal(D(2027, 3, 31), thirtyFirst.NextDue(D(2027, 3, 1)));
        Assert.Equal(D(2027, 2, 28), Monthly(30).NextDue(D(2027, 2, 10)));
        Assert.Equal(D(2027, 2, 28), Monthly(29).NextDue(D(2027, 2, 10)));
    }

    [Fact]
    public void The_next_due_day_is_today_or_later()
    {
        var third = Monthly(3);
        Assert.Equal(D(2026, 12, 3), third.NextDue(D(2026, 11, 30)));
        Assert.Equal(D(2026, 12, 3), third.NextDue(D(2026, 12, 3)));
        Assert.Equal(D(2027, 1, 3), third.NextDue(D(2026, 12, 4)));
        // December into the next year.
        Assert.Equal(D(2027, 1, 31), Monthly(31).NextDue(D(2027, 1, 1)));
        Assert.Equal(D(2027, 1, 3), third.NextDue(D(2026, 12, 31)));
    }

    [Fact]
    public void A_cycle_opens_its_lead_days_before_the_due_day_and_not_earlier()
    {
        var third = Monthly(3, lead: 5);
        Assert.Null(Open(third, D(2026, 11, 27)));
        Assert.Equal(D(2026, 12, 3), Open(third, D(2026, 11, 28)));
        Assert.Equal(D(2026, 12, 3), Open(third, D(2026, 12, 3)));
        // The day after the due day, the next cycle isn't open yet.
        Assert.Null(Open(third, D(2026, 12, 4)));

        // The window crosses the end of a short month: due 1 March, appears 26 February.
        Assert.Equal(D(2027, 3, 1), Open(Monthly(1, lead: 3), D(2027, 2, 26)));
        Assert.Null(Open(Monthly(1, lead: 3), D(2027, 2, 25)));

        // Due on the clamped last day of February.
        Assert.Equal(D(2027, 2, 28), Open(Monthly(31, lead: 2), D(2027, 2, 26)));
        Assert.Null(Open(Monthly(31, lead: 2), D(2027, 2, 25)));

        Assert.Equal(D(2026, 12, 3), Open(Monthly(3, lead: 0), D(2026, 12, 3)));
        Assert.Null(Open(Monthly(3, lead: 0), D(2026, 12, 2)));
    }

    [Fact]
    public void Weekly_routines_are_due_on_their_weekday()
    {
        var friday = Weekly(DayOfWeek.Friday, lead: 2);
        // Monday 30 November 2026.
        Assert.Equal(D(2026, 12, 4), friday.NextDue(D(2026, 11, 30)));
        Assert.Equal(D(2026, 12, 4), friday.NextDue(D(2026, 12, 4)));
        Assert.Equal(D(2026, 12, 11), friday.NextDue(D(2026, 12, 5)));
        Assert.Null(Open(friday, D(2026, 12, 1)));
        Assert.Equal(D(2026, 12, 4), Open(friday, D(2026, 12, 2)));
        Assert.Equal(D(2026, 12, 2), new RoutineCycle(D(2026, 12, 4), D(2026, 12, 4)).Appears(2));

        // A Sunday deadline from a Saturday, across the year's end.
        Assert.Equal(D(2027, 1, 3), Weekly(DayOfWeek.Sunday).NextDue(D(2027, 1, 2)));
        Assert.Equal(D(2027, 1, 3), Open(Weekly(DayOfWeek.Sunday), D(2027, 1, 2)));
    }

    [Fact]
    public void A_due_day_off_the_owners_week_moves_to_their_next_working_day()
    {
        // Friday 4 December 2026 and Saturday the 5th: off for a Sunday-to-Thursday week, Saturday off for Monday-to-Friday.
        var fourth = Monthly(4, lead: 2);
        Assert.Equal(new RoutineCycle(D(2026, 12, 4), D(2026, 12, 6)), fourth.NextCycle(D(2026, 12, 1), SundayToThursday));
        Assert.Equal(new RoutineCycle(D(2026, 12, 4), D(2026, 12, 4)), fourth.NextCycle(D(2026, 12, 1), MondayToFriday));
        Assert.Equal(new RoutineCycle(D(2026, 12, 5), D(2026, 12, 7)), Monthly(5).NextCycle(D(2026, 12, 1), MondayToFriday));

        // Lead days count back from the day it is actually due: Sunday the 6th, so it appears Friday the 4th, not Wednesday.
        Assert.Empty(fourth.OpenCycles(D(2026, 12, 3), SundayToThursday));
        Assert.Equal([new RoutineCycle(D(2026, 12, 4), D(2026, 12, 6))], fourth.OpenCycles(D(2026, 12, 4), SundayToThursday));
        // Still the December cycle on the 5th and 6th, after its nominal day has gone.
        Assert.Equal([D(2026, 12, 4)], fourth.OpenCycles(D(2026, 12, 6), SundayToThursday).Select(c => c.Cycle));
        Assert.Empty(fourth.OpenCycles(D(2026, 12, 7), SundayToThursday));

        // A weekly Friday routine for a Sunday-to-Thursday week is due on Sunday.
        Assert.Equal(new RoutineCycle(D(2026, 12, 4), D(2026, 12, 6)), Weekly(DayOfWeek.Friday).NextCycle(D(2026, 12, 5), SundayToThursday));
    }

    [Fact]
    public void A_month_end_due_day_moved_into_the_next_month_is_still_that_months_cycle()
    {
        // Friday 31 December 2027 moves to Sunday 2 January 2028 for a Sunday-to-Thursday week.
        var last = Monthly(31, lead: 3);
        var december = new RoutineCycle(D(2027, 12, 31), D(2028, 1, 2));
        Assert.Equal(december, last.NextCycle(D(2027, 12, 20), SundayToThursday));
        Assert.Equal([december], last.OpenCycles(D(2027, 12, 30), SundayToThursday));
        Assert.Equal([december], last.OpenCycles(D(2028, 1, 1), SundayToThursday));
        Assert.Equal([december], last.OpenCycles(D(2028, 1, 2), SundayToThursday));
        // Then January's: Monday 31 January 2028, a working day.
        Assert.Equal(new RoutineCycle(D(2028, 1, 31), D(2028, 1, 31)), last.NextCycle(D(2028, 1, 3), SundayToThursday));
        Assert.Empty(last.OpenCycles(D(2028, 1, 3), SundayToThursday));
    }

    [Fact]
    public void A_routine_from_someone_else_waits_to_be_accepted()
    {
        var owner = Guid.NewGuid();
        Assert.False(new Routine { Title = "Mine", OwnerId = owner, CreatedById = owner }.FromSomeoneElse);
        Assert.True(new Routine { Title = "From Dana", OwnerId = owner, CreatedById = Guid.NewGuid() }.FromSomeoneElse);
    }
}
