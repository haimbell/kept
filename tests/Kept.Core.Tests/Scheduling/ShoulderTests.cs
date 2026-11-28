using Kept.Core.Calendar;
using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

/// <summary>Steps 6 and 7 plus shoulders: switch costs, context batching, prep and wrap-up, planned vs actual.</summary>
public sealed class ShoulderTests
{
    public static TheoryData<string, string?, string?, string[]> Switches => new()
    {
        // First task 09:00–09:30 in context A; the second task's context decides whether a switch is reserved.
        { "same context: no switch", "email", "email", ["09:30–10:00"] },
        { "different context: 10 minutes reserved in front", "email", "ide", ["09:40–10:10"] },
        { "context to none is a switch too", "email", null, ["09:40–10:10"] },
        { "no context twice is no switch", null, null, ["09:30–10:00"] },
    };

    [Theory]
    [MemberData(nameof(Switches))]
    public void A_switch_cost_is_reserved_in_front_of_a_block_in_another_context(string because, string? first, string? second, string[] expected)
    {
        var plan = new PlanBuilder()
            .Settings(s => s with { DefaultSwitchMinutes = 10 })
            .Task("first", 30, t => t with { ContextId = first is null ? null : Id(first), Rank = 90 })
            .Task("second", 30, t => t with { ContextId = second is null ? null : Id(second), Rank = 10 })
            .Plan();

        Assert.True(expected.SequenceEqual(plan.Slots("second")), because);
    }

    [Fact]
    public void A_thirty_minute_slot_after_another_context_holds_twenty_minutes_of_work()
    {
        var plan = new PlanBuilder("09:00", "10:30")
            .Context("ide", 10)
            .Meeting("standup", "09:00", "09:30")
            .Meeting("review", "10:00", "10:30")
            .Task("fix", 20, t => t with { ContextId = Id("ide"), MinBlockMinutes = 20 })
            .Task("longer", 25, t => t with { ContextId = Id("ide"), MinBlockMinutes = 25 })
            .Plan();

        Assert.Equal(["09:40–10:00"], plan.Slots("fix"));
        Assert.Empty(plan.Slots("longer"));
    }

    [Fact]
    public void Switch_costs_use_the_contexts_own_cost()
    {
        var plan = new PlanBuilder()
            .Context("calls", 5)
            .Meeting("standup", "09:00", "09:30")
            .Task("call", 30, t => t with { ContextId = Id("calls") })
            .Plan();

        Assert.Equal(["09:35–10:05"], plan.Slots("call"));
        var shoulder = Assert.Single(plan.Shoulders);
        Assert.Equal((ShoulderKind.Switch, 5), (shoulder.Kind, shoulder.Minutes));
    }

    [Fact]
    public void Similar_work_is_batched_together()
    {
        // The earliest slot for the second email is 10:00 after the research; batching puts it right after the first email instead.
        var plan = new PlanBuilder("09:00", "13:00")
            .Settings(s => s with { DefaultSwitchMinutes = 10 })
            .Meeting("call", "11:00", "11:30")
            .Block("email 1", "11:30", "11:50", pinned: true)
            .Task("email 1", 20, t => t with { ContextId = Id("email"), Rank = 90 })
            .Task("research", 60, t => t with { ContextId = Id("ide"), Rank = 80 })
            .Task("email 2", 20, t => t with { ContextId = Id("email"), Rank = 70 })
            .Plan();

        Assert.Equal(["09:00–10:00"], plan.Slots("research"));
        Assert.Equal(["11:50–12:10"], plan.Slots("email 2"));
        Assert.Equal(1, plan.Report.SwitchCount);
    }

    [Fact]
    public void Batching_never_pushes_work_to_another_day()
    {
        var plan = new PlanBuilder("09:00", "11:00", days: 2)
            .Settings(s => s with { DefaultSwitchMinutes = 10 })
            .Block("email 1", "09:00", "09:20", pinned: true, day: 1)
            .Task("email 1", 20, t => t with { ContextId = Id("email"), Rank = 90 })
            .Task("research", 30, t => t with { ContextId = Id("ide"), Rank = 80 })
            .Task("email 2", 20, t => t with { ContextId = Id("email"), Rank = 70 })
            .Plan();

        Assert.Equal(T("09:40"), plan.Blocks.Single(b => b.TaskId == Id("email 2")).Start);
    }

    [Fact]
    public void Client_meetings_get_prep_and_wrap_up_internal_ones_do_not()
    {
        var plan = new PlanBuilder()
            .Settings(s => s with { ClientPrepMinutes = 15, ClientWrapUpMinutes = 10 })
            .Meeting("halden", "13:00", "14:00", MeetingAudience.Client)
            .Meeting("standup", "09:00", "09:30", MeetingAudience.Internal)
            .Plan();

        var shoulders = plan.Shoulders.Select(s => (s.Kind, PlanAssertions.Format(s.At))).ToArray();
        Assert.Equal([(ShoulderKind.Prep, "12:45–13:00"), (ShoulderKind.WrapUp, "14:00–14:10")], shoulders);
    }

    [Fact]
    public void Work_is_not_planned_into_prep_or_wrap_up()
    {
        var plan = new PlanBuilder("12:00", "15:00")
            .Settings(s => s with { ClientPrepMinutes = 15, ClientWrapUpMinutes = 10 })
            .Meeting("halden", "13:00", "14:00", MeetingAudience.Client)
            .Task("a", 60, t => t with { Rank = 90 })
            .Task("b", 50, t => t with { Rank = 80 })
            .Plan();

        Assert.Equal(["14:10–15:00"], plan.Slots("b"));
        Assert.Empty(plan.Slots("a"));
        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("a"));
    }

    /// <summary>The MainActual design: a day that looks like 5 h 40 takes 6 h 30 with its shoulders.</summary>
    [Fact]
    public void Actual_time_adds_the_shoulders_to_what_the_day_looks_like()
    {
        var plan = new PlanBuilder("09:00", "18:00")
            .Settings(s => s with { DefaultSwitchMinutes = 10, ClientPrepMinutes = 15, ClientWrapUpMinutes = 10 })
            .Meeting("standup", "09:00", "09:30")
            .Constant("lunch", "12:00", "14:00", 45)
            .Meeting("halden", "13:00", "14:00", MeetingAudience.Client)
            .Task("research", 200, t => t with { ContextId = Id("ide"), Splittable = true, MinBlockMinutes = 60, Rank = 70 })
            .Task("reply", 20, t => t with { ContextId = Id("email"), Rank = 60 })
            .Plan();

        var day = plan.Days.Single();
        Assert.Equal(30 + 60, day.MeetingMinutes);
        Assert.Equal(220, day.TaskMinutes);
        Assert.Equal(310, day.PlannedMinutes);
        Assert.Equal(15, day.PrepMinutes);
        Assert.Equal(10, day.WrapUpMinutes);
        // Switches: standup → research, research → reply. None after the call's wrap-up.
        Assert.Equal(2, day.SwitchCount);
        Assert.Equal(20, day.SwitchMinutes);
        Assert.Equal(310 + 20 + 15 + 10, day.ActualMinutes);
        Assert.Equal(45, day.ConstantMinutes);
        Assert.Equal(540 - 45, day.AvailableMinutes);
        Assert.Equal(["09:40–12:00", "14:10–15:10"], plan.Slots("research"));
        Assert.Equal(["15:20–15:40"], plan.Slots("reply"));
    }

    [Fact]
    public void After_a_wrap_up_or_a_constant_there_is_no_extra_switch()
    {
        var plan = new PlanBuilder("12:00", "16:00")
            .Settings(s => s with { DefaultSwitchMinutes = 10, ClientWrapUpMinutes = 10 })
            .Constant("lunch", "12:00", "13:00", 60)
            .Meeting("halden", "14:00", "15:00", MeetingAudience.Client)
            .Task("a", 60, t => t with { ContextId = Id("ide"), Rank = 90 })
            .Task("b", 50, t => t with { ContextId = Id("ide"), Rank = 80 })
            .Plan();

        Assert.Equal(["13:00–14:00"], plan.Slots("a"));
        Assert.Equal(["15:10–16:00"], plan.Slots("b"));
        Assert.DoesNotContain(plan.Shoulders, s => s.Kind == ShoulderKind.Switch);
    }
}
