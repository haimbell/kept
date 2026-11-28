using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

/// <summary>Step 3: deadline-bound work first, before its target, moving, splitting or shrinking flexible work.</summary>
public sealed class DeadlineTests
{
    private static Func<SchedTask, SchedTask> Due(string target, string? deadline = null) => t => t with
    {
        TimeClass = TimeClass.DeadlineBound,
        TargetAt = T(target),
        DeadlineAt = deadline is null ? null : T(deadline),
    };

    [Fact]
    public void Deadline_bound_work_goes_before_higher_ranked_flexible_work()
    {
        var plan = new PlanBuilder()
            .Task("research", 120, t => t with { Rank = 100, Horizon = Horizon.Today })
            .Task("reply", 30, Due("10:00"))
            .Plan();

        Assert.Equal(["09:00–09:30"], plan.Slots("reply"));
        Assert.Equal(["09:30–11:30"], plan.Slots("research"));
    }

    [Fact]
    public void Deadline_bound_work_is_placed_in_deadline_order()
    {
        var plan = new PlanBuilder()
            .Task("later", 30, Due("16:00"))
            .Task("sooner", 30, Due("12:00"))
            .Plan();

        Assert.Equal(["09:00–09:30"], plan.Slots("sooner"));
        Assert.Equal(["09:30–10:00"], plan.Slots("later"));
    }

    public static TheoryData<string, string, string?, RiskKind?> Risks => new()
    {
        // Free from 11:00 only (meeting 9–11); a 30-minute reply.
        { "fits before target", "12:00", "14:00", null },
        { "only after target, before deadline", "10:00", "14:00", RiskKind.PastTarget },
        { "only after the deadline", "10:00", "10:30", RiskKind.PastDeadline },
        { "target without deadline missed", "10:00", null, RiskKind.PastTarget },
    };

    [Theory]
    [MemberData(nameof(Risks))]
    public void Deadlines_at_risk_are_reported(string because, string target, string? deadline, RiskKind? expected)
    {
        var plan = new PlanBuilder().Meeting("board", "09:00", "11:00").Task("reply", 30, Due(target, deadline)).Plan();

        Assert.Equal(["11:00–11:30"], plan.Slots("reply"));
        Assert.True(expected == plan.Report.AtRisk.SingleOrDefault()?.Kind, because);
    }

    [Fact]
    public void Deadline_bound_work_that_cannot_fit_anywhere_is_at_risk_and_not_fitted()
    {
        var plan = new PlanBuilder("09:00", "10:00").Task("reply", 120, Due("09:30")).Plan();

        Assert.Contains(plan.Report.AtRisk, r => r.TaskId == Id("reply") && r.Kind == RiskKind.NotPlaced);
        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("reply"));
    }

    [Fact]
    public void Fixed_events_never_move_for_deadline_work()
    {
        var plan = new PlanBuilder("09:00", "10:00")
            .Meeting("call", "09:00", "10:00", MeetingAudience.Client)
            .Task("reply", 30, Due("09:30"))
            .Plan();

        Assert.Empty(plan.Slots("reply"));
        Assert.Contains(plan.Report.AtRisk, r => r.Kind == RiskKind.NotPlaced);
    }

    /// <summary>The design's day: a client reply lands in the morning, research is split around it and the client call.</summary>
    [Fact]
    public void A_reply_splits_flexible_research_around_it_and_says_so()
    {
        var day = new PlanBuilder("09:00", "18:00")
            .Meeting("standup", "09:00", "09:30")
            .Constant("lunch", "12:00", "14:00", 60)
            .Meeting("halden", "13:00", "14:00", MeetingAudience.Client)
            .Task("research", 240, t => t with { Splittable = true, MinBlockMinutes = 60, Rank = 70 });
        var before = day.Plan();
        Assert.Equal(["09:30–12:00", "14:00–15:30"], before.Slots("research"));

        // At 10:40 the client email arrives; 70 minutes of research are done.
        var after = day.Saved(before).Now("10:40")
            .Change("research", t => t with { RemainingMinutes = 240 - 70 })
            .Task("reply", 30, t => t with { TimeClass = TimeClass.DeadlineBound, TargetAt = T("12:00"), DeadlineAt = T("14:00") })
            .Plan();

        // The reply comes at the next natural break (within 15 minutes); research splits around it.
        Assert.Equal(["10:55–11:25"], after.Slots("reply"));
        Assert.Equal(["09:30–10:55", "14:00–16:35"], after.Slots("research"));
        Assert.Empty(after.Report.AtRisk);
        var move = Assert.Single(after.Report.Moves, m => m.TaskId == Id("research"));
        Assert.Equal(MoveCause.DeadlineWork, move.Cause);
        Assert.Equal(Id("reply"), move.CauseTaskId);
    }

    [Fact]
    public void Deadline_work_pushes_a_recurring_budget_back_and_flags_it_below_minimum()
    {
        var plan = new PlanBuilder("09:00", "10:00")
            .Recurring("check-ins", 60, 60, 60)
            .Task("reply", 30, Due("10:00"))
            .Plan();

        Assert.Equal(["09:00–09:30"], plan.Slots("reply"));
        Assert.Equal(["09:30–10:00"], plan.Slots("check-ins"));
        Assert.Contains(plan.Report.RecurringShort, r => r.RecurringId == Id("check-ins") && r.PlacedMinutes == 30);
    }
}
