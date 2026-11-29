using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

/// <summary>What the person does by hand on the calendar: a dragged (pinned) block, a moved constant, "Replan week".</summary>
public sealed class DirectEditTests
{
    [Fact]
    public void A_dragged_task_stays_exactly_where_it_was_dropped_and_the_rest_flows_around_it()
    {
        var builder = new PlanBuilder()
            .Task("research", 120, t => t with { Rank = 70 })
            .Task("report", 90, t => t with { Rank = 50 })
            .Task("emails", 30, t => t with { Rank = 40 });
        var first = builder.Plan();
        Assert.Equal(["09:00–11:00"], first.Slots("research"));

        // The person drags the report to 09:30: research no longer fits before it, emails do.
        var second = builder.Saved(first).Block("report", "09:30", "11:00", pinned: true).Plan();

        Assert.Equal(["09:30–11:00"], second.Slots("report"));
        Assert.True(second.Blocks.Single(b => b.TaskId == Id("report")).Pinned);
        Assert.Equal(["11:00–13:00"], second.Slots("research"));
        Assert.Equal(["09:00–09:30"], second.Slots("emails"));
    }

    [Fact]
    public void A_pinned_block_counts_toward_its_task_so_nothing_else_is_planned_for_it()
    {
        var plan = new PlanBuilder()
            .Block("report", "15:00", "16:30", pinned: true)
            .Task("report", 90)
            .Plan();

        Assert.Equal(["15:00–16:30"], plan.Slots("report"));
        Assert.Empty(plan.Report.NotFitted);
    }

    [Fact]
    public void A_pinned_block_stays_put_through_a_reflow()
    {
        var request = new PlanBuilder()
            .Meeting("board", "09:00", "10:00")
            .Block("report", "14:00", "15:00", pinned: true)
            .Block("research", "15:00", "16:00")
            .Task("report", 60)
            .Task("research", 60)
            .Request() with { Reflow = true };

        var plan = new RuleBasedScheduler().Plan(request);

        Assert.Equal(["14:00–15:00"], plan.Slots("report"));
        Assert.Equal(["10:00–11:00"], plan.Slots("research"));
    }

    [Fact]
    public void Replan_week_places_unpinned_work_afresh_and_reports_the_move()
    {
        // The board meeting was cancelled. A normal replan keeps the report where it was; "Replan week" pulls it forward.
        var first = new PlanBuilder().Meeting("board", "09:00", "11:00").Task("report", 60).Plan();
        var stable = new PlanBuilder().Task("report", 60).Saved(first);

        Assert.Equal(["11:00–12:00"], stable.Plan().Slots("report"));
        var reflowed = new RuleBasedScheduler().Plan(stable.Request() with { Reflow = true });

        Assert.Equal(["09:00–10:00"], reflowed.Slots("report"));
        var move = Assert.Single(reflowed.Report.Moves);
        Assert.Equal(MoveKind.Moved, move.Kind);
    }

    [Fact]
    public void A_constant_moved_for_one_day_keeps_exactly_that_room_and_work_moves_out_of_it()
    {
        var builder = new PlanBuilder()
            .Constant("lunch", "12:00", "14:00", 45)
            .Task("research", 60, t => t with { Rank = 70 })
            .Task("report", 180, t => t with { Rank = 50 });
        var first = builder.Plan();
        Assert.Equal(["12:45–15:45"], first.Slots("report"));

        // Lunch dragged to 13:30–14:15 that day: a fixed window as long as the room. The report sat there, so it moves.
        var moved = new PlanBuilder()
            .Constant("lunch", "13:30", "14:15", 45)
            .Task("research", 60, t => t with { Rank = 70 })
            .Task("report", 180, t => t with { Rank = 50 })
            .Saved(first)
            .Plan();

        var lunch = Assert.Single(moved.Constants);
        Assert.Equal("13:30–14:15", PlanAssertions.Format(new Interval(lunch.Start, lunch.End)));
        Assert.Equal(["10:00–13:00"], moved.Slots("report"));
        Assert.Equal(MoveCause.Constant, Assert.Single(moved.Report.Moves).Cause);
    }
}
