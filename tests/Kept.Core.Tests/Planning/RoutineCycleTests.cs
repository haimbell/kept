using Kept.Core.Planning;

namespace Kept.Core.Tests.Planning;

/// <summary>Routine cycles: due days through short months and weeks, and the day each cycle's task appears.</summary>
public sealed class RoutineCycleTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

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
        Assert.Null(third.OpenCycle(D(2026, 11, 27)));
        Assert.Equal(D(2026, 12, 3), third.OpenCycle(D(2026, 11, 28)));
        Assert.Equal(D(2026, 12, 3), third.OpenCycle(D(2026, 12, 3)));
        // The day after the due day, the next cycle isn't open yet.
        Assert.Null(third.OpenCycle(D(2026, 12, 4)));

        // The window crosses the end of a short month: due 1 March, appears 26 February.
        Assert.Equal(D(2027, 3, 1), Monthly(1, lead: 3).OpenCycle(D(2027, 2, 26)));
        Assert.Null(Monthly(1, lead: 3).OpenCycle(D(2027, 2, 25)));

        // Due on the clamped last day of February.
        Assert.Equal(D(2027, 2, 28), Monthly(31, lead: 2).OpenCycle(D(2027, 2, 26)));
        Assert.Null(Monthly(31, lead: 2).OpenCycle(D(2027, 2, 25)));

        Assert.Equal(D(2026, 12, 3), Monthly(3, lead: 0).OpenCycle(D(2026, 12, 3)));
        Assert.Null(Monthly(3, lead: 0).OpenCycle(D(2026, 12, 2)));
    }

    [Fact]
    public void Weekly_routines_are_due_on_their_weekday()
    {
        var friday = Weekly(DayOfWeek.Friday, lead: 2);
        // Monday 30 November 2026.
        Assert.Equal(D(2026, 12, 4), friday.NextDue(D(2026, 11, 30)));
        Assert.Equal(D(2026, 12, 4), friday.NextDue(D(2026, 12, 4)));
        Assert.Equal(D(2026, 12, 11), friday.NextDue(D(2026, 12, 5)));
        Assert.Null(friday.OpenCycle(D(2026, 12, 1)));
        Assert.Equal(D(2026, 12, 4), friday.OpenCycle(D(2026, 12, 2)));
        Assert.Equal(D(2026, 12, 2), RoutineCycles.Appears(D(2026, 12, 4), 2));

        // A Sunday deadline from a Saturday, across the year's end.
        Assert.Equal(D(2027, 1, 3), Weekly(DayOfWeek.Sunday).NextDue(D(2027, 1, 2)));
        Assert.Equal(D(2027, 1, 3), Weekly(DayOfWeek.Sunday).OpenCycle(D(2027, 1, 2)));
    }

    [Fact]
    public void A_routine_from_someone_else_waits_to_be_accepted()
    {
        var owner = Guid.NewGuid();
        Assert.False(new Routine { Title = "Mine", OwnerId = owner, CreatedById = owner }.FromSomeoneElse);
        Assert.True(new Routine { Title = "From Dana", OwnerId = owner, CreatedById = Guid.NewGuid() }.FromSomeoneElse);
    }
}
