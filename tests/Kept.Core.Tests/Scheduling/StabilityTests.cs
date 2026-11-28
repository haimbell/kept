using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

/// <summary>Stability, pinned blocks, the interrupt replan and the dry-run capacity check.</summary>
public sealed class StabilityTests
{
    private static PlanBuilder Week() => new PlanBuilder("09:00", "17:00", days: 2)
        .Settings(s => s with { DefaultSwitchMinutes = 10, ClientPrepMinutes = 15, ClientWrapUpMinutes = 10 })
        .Meeting("standup", "09:00", "09:30")
        .Meeting("client", "14:00", "15:00", MeetingAudience.Client)
        .Task("research", 240, t => t with { Splittable = true, MinBlockMinutes = 60, ContextId = Id("ide"), Rank = 70 })
        .Task("report", 90, t => t with { ContextId = Id("docs"), Rank = 50 })
        .Task("cleanup", 60, t => t with { Horizon = Horizon.WhenThereIsRoom });

    [Fact]
    public void Replanning_an_unchanged_plan_moves_nothing()
    {
        var builder = Week();
        var first = builder.Plan();
        var second = builder.Saved(first).Now("10:00").Change("research", t => t with { RemainingMinutes = 240 - 20 }).Plan();

        Assert.Empty(second.Report.Moves);
        Assert.Equal(first.Blocks.Select(b => b.At), second.Blocks.Select(b => b.At));
        Assert.All(second.Blocks, b => Assert.NotNull(b.ExistingId));
    }

    [Fact]
    public void A_first_plan_reports_every_block_as_added()
    {
        var plan = Week().Plan();

        Assert.All(plan.Report.Moves, m => Assert.Equal((MoveKind.Added, MoveCause.New), (m.Kind, m.Cause)));
        Assert.Equal(3, plan.Report.Moves.Count);
    }

    [Fact]
    public void Earlier_free_time_does_not_pull_settled_work_forward()
    {
        var builder = new PlanBuilder()
            .Meeting("board", "09:00", "11:00")
            .Task("report", 60);
        var first = builder.Plan();
        Assert.Equal(["11:00–12:00"], first.Slots("report"));

        // The board meeting is cancelled: the report stays where the person expects it.
        var second = new PlanBuilder().Task("report", 60).Saved(first).Plan();

        Assert.Equal(["11:00–12:00"], second.Slots("report"));
        Assert.Empty(second.Report.Moves);
    }

    public static TheoryData<string, MoveCause> Causes => new()
    {
        { "meeting", MoveCause.CalendarEvent },
        { "higher", MoveCause.HigherPriority },
        { "deadline", MoveCause.DeadlineWork },
        { "effort", MoveCause.EffortChanged },
    };

    [Theory]
    [MemberData(nameof(Causes))]
    public void Every_move_says_why(string change, MoveCause expected)
    {
        var builder = new PlanBuilder().Task("report", 60, t => t with { Rank = 50 });
        var first = builder.Plan();
        builder.Saved(first);
        switch (change)
        {
            case "meeting": builder.Meeting("new call", "09:00", "09:30"); break;
            case "higher": builder.Task("urgent", 60, t => t with { Rank = 90 }); break;
            case "deadline": builder.Task("reply", 30, t => t with { TimeClass = TimeClass.DeadlineBound, TargetAt = T("10:00") }); break;
            case "effort": builder.Change("report", t => t with { RemainingMinutes = 90 }); break;
        }

        var move = Assert.Single(builder.Plan().Report.Moves, m => m.TaskId == Id("report"));
        Assert.Equal(expected, move.Cause);
        Assert.Equal(["09:00–10:00"], move.Before.Formats());
        if (expected is MoveCause.HigherPriority)
        {
            Assert.Equal(Id("urgent"), move.CauseTaskId);
        }
    }

    [Fact]
    public void Pinned_blocks_never_move_even_for_deadline_work()
    {
        var plan = new PlanBuilder("09:00", "11:00")
            .Block("focus", "09:00", "10:00", pinned: true)
            .Task("focus", 60)
            .Task("reply", 30, t => t with { TimeClass = TimeClass.DeadlineBound, TargetAt = T("10:00") })
            .Plan();

        Assert.Equal(["09:00–10:00"], plan.Slots("focus"));
        Assert.True(plan.Blocks.Single(b => b.TaskId == Id("focus")).Pinned);
        Assert.Equal(["10:00–10:30"], plan.Slots("reply"));
        Assert.Contains(plan.Report.AtRisk, r => r.TaskId == Id("reply") && r.Kind == RiskKind.PastTarget);
    }

    [Fact]
    public void Blocks_in_the_past_are_kept_as_history()
    {
        var plan = new PlanBuilder()
            .Now("12:00")
            .Block("morning", "09:00", "10:00")
            .Task("morning", 0)
            .Plan();

        Assert.Equal(["09:00–10:00"], plan.Slots("morning"));
        Assert.True(plan.Blocks.Single().Kept);
        Assert.Empty(plan.Report.Moves);
    }

    [Fact]
    public void Blocks_of_finished_work_leave_the_future_plan()
    {
        var plan = new PlanBuilder().Now("08:00").Block("done", "10:00", "11:00").Plan();

        Assert.Empty(plan.Blocks);
    }

    [Fact]
    public void An_interrupt_only_touches_the_rest_of_today()
    {
        var builder = Week();
        var first = builder.Plan();
        var tomorrow = first.Blocks.Where(b => b.Start >= T("00:00", 1)).Select(b => b.At).ToList();

        var replanned = builder.Saved(first).Now("10:00").Interrupt(until: "23:59")
            .Change("research", t => t with { RemainingMinutes = 240 - 20 })
            .Task("signup", 30, t => t with { TimeClass = TimeClass.DeadlineBound, TargetAt = T("11:00") })
            .Plan();

        Assert.Equal(tomorrow, replanned.Blocks.Where(b => b.Start >= T("00:00", 1)).Select(b => b.At));
        // Research under way runs to the natural break (10:15); the switch out of it costs 10 minutes.
        Assert.Equal(["10:25–10:55"], replanned.Slots("signup"));
    }

    [Fact]
    public void An_interrupt_does_not_pull_in_new_flexible_work()
    {
        var plan = new PlanBuilder().Now("10:00").Interrupt(until: "23:59").Task("new idea", 30).Plan();

        Assert.Empty(plan.Blocks);
        Assert.Empty(plan.Report.NotFitted);
    }

    [Fact]
    public void Fit_says_whether_it_fits_and_what_would_move_without_changing_anything()
    {
        var builder = new PlanBuilder("09:00", "12:00").Task("report", 120, t => t with { Rank = 50 });
        var request = builder.Request();

        var fit = builder.Fit("review", 60, t => t with { Rank = 80 });

        Assert.True(fit.Fits);
        Assert.Equal(["09:00–10:00"], fit.Placement.Formats());
        var move = Assert.Single(fit.Moves);
        Assert.Equal((Id("report"), MoveCause.HigherPriority, Id("review")), (move.TaskId!.Value, move.Cause, move.CauseTaskId!.Value));
        Assert.Equal(["10:00–12:00"], move.After.Formats());
        Assert.Equal(request, builder.Request());
    }

    public static TheoryData<string, int, bool, RiskKind?> Fits => new()
    {
        { "fits before the deadline", 30, true, null },
        { "too big for the day", 400, false, RiskKind.NotPlaced },
    };

    [Theory]
    [MemberData(nameof(Fits))]
    public void Fit_answers_for_deadline_work(string because, int minutes, bool fits, RiskKind? risk)
    {
        var fit = new PlanBuilder("09:00", "15:00")
            .Fit("ask", minutes, t => t with { TimeClass = TimeClass.DeadlineBound, TargetAt = T("12:00"), DeadlineAt = T("15:00") });

        Assert.True(fits == fit.Fits, because);
        Assert.Equal(risk, fit.Risk?.Kind);
    }

    [Fact]
    public void Fit_with_nothing_moving_reports_no_moves()
    {
        var fit = new PlanBuilder().Task("report", 60).Fit("small", 15);

        Assert.True(fit.Fits);
        Assert.Empty(fit.Moves);
    }
}
