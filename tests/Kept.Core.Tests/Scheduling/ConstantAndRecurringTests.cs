using Kept.Core.Calendar;
using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

/// <summary>Constants' reserved room and step 8, recurring budgets.</summary>
public sealed class ConstantAndRecurringTests
{
    public static TheoryData<string, string, string, int, string[], string, bool> Constants => new()
    {
        { "room at the start of the window", "12:00", "14:00", 45, [], "12:00–12:45", false },
        { "room moves past a meeting inside the window", "12:00", "14:00", 45, ["12:00", "12:30"], "12:30–13:15", false },
        { "a fixed-time constant", "15:30", "16:15", 45, [], "15:30–16:15", false },
        { "squeezed when the window is full", "12:00", "13:00", 45, ["12:00", "12:30"], "12:30–13:00", true },
    };

    [Theory]
    [MemberData(nameof(Constants))]
    public void Constants_get_room_inside_their_window(string because, string from, string to, int minutes, string[] meeting, string expected, bool squeezed)
    {
        var builder = new PlanBuilder().Constant("lunch", from, to, minutes);
        if (meeting.Length == 2)
        {
            builder.Meeting("m", meeting[0], meeting[1]);
        }

        var plan = builder.Plan();

        var room = Assert.Single(plan.Constants);
        Assert.True(expected == PlanAssertions.Format(new Interval(room.Start, room.End)), because);
        Assert.Equal(squeezed, plan.Report.ConstantsSqueezed.Contains(Id("lunch")));
    }

    [Fact]
    public void Work_is_planned_around_constants()
    {
        var plan = new PlanBuilder("11:00", "14:00")
            .Constant("lunch", "12:00", "14:00", 60)
            .Task("long", 120)
            .Plan();

        Assert.Equal(["12:00–13:00"], plan.Constants.Select(c => PlanAssertions.Format(new Interval(c.Start, c.End))));
        Assert.Empty(plan.Slots("long"));
        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("long"));
    }

    [Fact]
    public void A_constant_outside_working_hours_needs_no_room()
    {
        var plan = new PlanBuilder().Constant("walk", "07:00", "08:00", 60).Plan();

        Assert.Empty(plan.Constants);
        Assert.Empty(plan.Report.ConstantsSqueezed);
    }

    [Fact]
    public void Available_time_is_working_time_minus_constants()
    {
        var plan = new PlanBuilder().Constant("lunch", "12:00", "14:00", 45).Plan();

        Assert.Equal(480 - 45, plan.Days.Single().AvailableMinutes);
        Assert.Equal(45, plan.Days.Single().ConstantMinutes);
    }

    public static TheoryData<string, int, int, int, bool, int> Budgets => new()
    {
        // 09:00–12:00 is 180 minutes; a 120-minute task of rank 80 competes with the budget (rank 50).
        { "minimum and target fit", 30, 60, 90, false, 60 },
        { "grows only to target by default", 30, 60, 180, false, 60 },
        { "grows to maximum only while time remains", 30, 60, 90, true, 60 },
        { "a higher-ranked task pushes the budget back to its minimum", 60, 120, 120, false, 60 },
    };

    [Theory]
    [MemberData(nameof(Budgets))]
    public void Recurring_budgets_reserve_their_minimum_then_grow(string because, int min, int target, int max, bool growToMax, int expectedMinutes)
    {
        var plan = new PlanBuilder("09:00", "12:00")
            .Settings(s => s with { GrowRecurringToMax = growToMax })
            .Task("task", 120, t => t with { Rank = 80 })
            .Recurring("check-ins", min, target, max)
            .Plan();

        var minutes = plan.Blocks.Where(b => b.RecurringId == Id("check-ins")).Sum(b => b.Minutes);
        Assert.True(expectedMinutes == minutes, $"{because}: {minutes}");
        Assert.Equal(120, plan.Blocks.Where(b => b.TaskId == Id("task")).Sum(b => b.Minutes));
    }

    [Fact]
    public void Grow_to_maximum_fills_only_when_asked()
    {
        var off = new PlanBuilder("09:00", "12:00").Recurring("admin", 30, 60, 120).Plan();
        var on = new PlanBuilder("09:00", "12:00").Settings(s => s with { GrowRecurringToMax = true }).Recurring("admin", 30, 60, 120).Plan();

        Assert.Equal(60, off.Blocks.Sum(b => b.Minutes));
        Assert.Equal(120, on.Blocks.Sum(b => b.Minutes));
    }

    [Fact]
    public void Lower_ranked_tasks_cannot_eat_a_budgets_minimum()
    {
        var plan = new PlanBuilder("09:00", "11:00")
            .Recurring("check-ins", 60, 60, 60, r => r with { Rank = 10 })
            .Task("task", 120, t => t with { Rank = 90, Splittable = true, MinBlockMinutes = 15 })
            .Plan();

        Assert.Equal(60, plan.Blocks.Where(b => b.RecurringId == Id("check-ins")).Sum(b => b.Minutes));
        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("task") && n.Reason == NotFittedReason.RoomKeptForRecurring && n.MissingMinutes == 60);
    }

    [Fact]
    public void Budget_already_used_before_now_counts()
    {
        var plan = new PlanBuilder("09:00", "12:00")
            .Now("10:00")
            .Block("check-ins", "09:00", "09:30", recurring: true)
            .Recurring("check-ins", 0, 30, 60) // the caller already took the 30 minutes done off the budget
            .Plan();

        Assert.Equal(["09:00–09:30", "10:00–10:30"], plan.Slots("check-ins"));
    }
}
