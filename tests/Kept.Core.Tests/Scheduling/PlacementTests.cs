using Kept.Core.Calendar;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using static Kept.Core.Tests.Scheduling.PlanBuilder;

namespace Kept.Core.Tests.Scheduling;

/// <summary>Steps 1, 4, 5 and 9: free time, ordering, minimum blocks, splitting, free time left free.</summary>
public sealed class PlacementTests
{
    [Fact]
    public void An_empty_day_is_all_free()
    {
        var plan = new PlanBuilder().Plan();

        Assert.Empty(plan.Blocks);
        Assert.Equal(["09:00–17:00"], plan.Free.Formats());
        Assert.Equal(480, plan.Days.Single().FreeMinutes);
    }

    [Fact]
    public void Meetings_and_leave_are_never_planned_over()
    {
        var plan = new PlanBuilder()
            .Meeting("standup", "09:00", "09:30")
            .Leave("out", "13:00", "17:00")
            .Task("write", 60)
            .Task("review", 180, t => t with { Splittable = true, MinBlockMinutes = 30 })
            .Plan();

        Assert.Equal(["09:30–10:30"], plan.Slots("write"));
        Assert.Equal(["10:30–13:00"], plan.Slots("review"));
        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("review") && n.MissingMinutes == 30);
    }

    [Fact]
    public void An_all_day_note_takes_no_time_but_all_day_leave_takes_the_day()
    {
        var noted = new PlanBuilder().Note("birthday").Task("write", 60).Plan();
        Assert.Equal(["09:00–10:00"], noted.Slots("write"));
        Assert.Equal(420, noted.Days.Single().FreeMinutes);

        var away = new PlanBuilder().Leave("away", "00:00", "23:59").Task("write", 60).Plan();
        Assert.Empty(away.Slots("write"));
        Assert.Equal(0, away.Days.Single().FreeMinutes);
    }

    [Theory]
    [InlineData(true, false, null, CalendarEventKind.Note)]
    [InlineData(true, true, null, CalendarEventKind.Leave)]
    [InlineData(true, false, true, CalendarEventKind.Leave)]
    [InlineData(true, true, false, CalendarEventKind.Note)]
    [InlineData(false, true, null, CalendarEventKind.Leave)]
    [InlineData(false, false, null, CalendarEventKind.Meeting)]
    public void Only_out_of_office_blocks_unless_the_person_says_otherwise(bool allDay, bool outOfOffice, bool? blocks, CalendarEventKind kind)
    {
        var e = new CalendarEvent { Title = "x", AllDay = allDay, OutOfOffice = outOfOffice, Blocks = blocks };
        e.Classify();
        Assert.Equal(kind, e.Kind);
    }

    public static TheoryData<string, int, int, bool, string[]> MinimumBlocks => new()
    {
        // A 20-minute gap can't hold a task whose minimum block is 30, even if the effort is 5 minutes.
        { "small task with long minimum skips the short gap", 5, 30, false, ["10:00–10:05"] },
        { "small task with short minimum takes the first gap", 5, 15, false, ["09:00–09:05"] },
        { "non-splittable takes the first slot long enough", 60, 15, false, ["10:00–11:00"] },
        { "splittable fills the short gap, rest after", 60, 15, true, ["09:00–09:20", "10:00–10:40"] },
        // 50 minutes with a 30-minute minimum can't leave a 20-minute leftover in the gap, so it goes whole.
        { "splittable never leaves a piece below the minimum", 50, 30, true, ["10:00–10:50"] },
    };

    [Theory]
    [MemberData(nameof(MinimumBlocks))]
    public void Tasks_never_land_in_a_slot_shorter_than_their_minimum(string because, int effort, int minBlock, bool splittable, string[] expected)
    {
        var plan = new PlanBuilder("09:00", "12:00")
            .Meeting("call", "09:20", "10:00")
            .Task("task", effort, t => t with { MinBlockMinutes = minBlock, Splittable = splittable })
            .Plan();

        Assert.True(expected.SequenceEqual(plan.Slots("task")), because);
    }

    [Fact]
    public void Slots_shorter_than_fifteen_minutes_are_not_free_time()
    {
        var plan = new PlanBuilder("09:00", "11:00")
            .Meeting("a", "09:00", "09:50")
            .Meeting("b", "10:00", "11:00")
            .Task("tiny", 5, t => t with { MinBlockMinutes = 5 })
            .Plan();

        Assert.Empty(plan.Slots("tiny"));
        Assert.Empty(plan.Free);
        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("tiny"));
    }

    public static TheoryData<string, string[]> Orderings => new()
    {
        // Each case: two tasks a and b of 60 minutes; who goes first.
        { "horizon before rank", ["b", "a"] },
        { "rank within a horizon", ["b", "a"] },
        { "earlier deadline breaks a rank tie", ["b", "a"] },
        { "older commitment breaks the next tie", ["b", "a"] },
        { "oldest task last", ["a", "b"] },
    };

    [Theory]
    [MemberData(nameof(Orderings))]
    public void Flexible_work_is_ordered_by_horizon_rank_deadline_and_commitment(string rule, string[] expectedOrder)
    {
        Func<SchedTask, SchedTask> a, b;
        switch (rule)
        {
            case "horizon before rank":
                a = t => t with { Horizon = Horizon.ThisWeek, Rank = 90 };
                b = t => t with { Horizon = Horizon.Today, Rank = 10 };
                break;
            case "rank within a horizon":
                a = t => t with { Rank = 40 };
                b = t => t with { Rank = 60 };
                break;
            case "earlier deadline breaks a rank tie":
                a = t => t with { DeadlineAt = T("17:00", 1) };
                b = t => t with { DeadlineAt = T("17:00") };
                break;
            case "older commitment breaks the next tie":
                a = t => t with { CommittedAt = T("08:00") };
                b = t => t with { CommittedAt = T("07:00") };
                break;
            default:
                a = t => t;
                b = t => t;
                break;
        }

        var plan = new PlanBuilder().Task("a", 60, a).Task("b", 60, b).Plan();

        var order = plan.Blocks.OrderBy(x => x.Start).Select(x => x.TaskId == Id("a") ? "a" : "b").ToArray();
        Assert.Equal(expectedOrder, order);
    }

    [Fact]
    public void Free_time_is_left_free()
    {
        var plan = new PlanBuilder().Task("one", 60).Plan();

        Assert.Equal(["10:00–17:00"], plan.Free.Formats());
        Assert.Equal(60, plan.Days.Single().TaskMinutes);
    }

    [Fact]
    public void Work_is_planned_across_days_when_today_is_full()
    {
        var plan = new PlanBuilder("09:00", "11:00", days: 2)
            .Task("a", 120)
            .Task("b", 60)
            .Plan();

        Assert.Equal(["09:00–11:00"], plan.Slots("a"));
        Assert.Equal(["09:00–10:00"], plan.Slots("b"));
        Assert.Equal(Thursday.AddDays(1), DateOnly.FromDateTime(plan.Blocks.Single(x => x.TaskId == Id("b")).Start.UtcDateTime));
    }

    [Fact]
    public void Split_parts_are_numbered()
    {
        var plan = new PlanBuilder("09:00", "12:00")
            .Meeting("call", "10:00", "11:00")
            .Task("research", 120, t => t with { Splittable = true, MinBlockMinutes = 30 })
            .Plan();

        var parts = plan.Blocks.Where(b => b.TaskId == Id("research")).Select(b => (b.Part, b.PartCount)).ToArray();
        Assert.Equal([(1, 2), (2, 2)], parts);
    }

    [Fact]
    public void Dependencies_wait_for_the_work_they_depend_on()
    {
        var plan = new PlanBuilder()
            .Task("chase", 15, t => t with { Rank = 90, DependsOn = [Id("reach out")] })
            .Task("reach out", 30, t => t with { Rank = 10 })
            .Plan();

        Assert.Equal(["09:00–09:30"], plan.Slots("reach out"));
        Assert.Equal(["09:30–09:45"], plan.Slots("chase"));
    }

    [Fact]
    public void A_wait_is_respected()
    {
        var plan = new PlanBuilder(days: 3)
            .Task("chase", 15, t => t with { NotBefore = T("09:00", 2) })
            .Plan();

        Assert.Equal(T("09:00", 2), plan.Blocks.Single().Start);
    }

    [Fact]
    public void Work_that_depends_on_unplaceable_work_is_not_fitted_and_says_why()
    {
        var plan = new PlanBuilder("09:00", "10:00")
            .Task("big", 120)
            .Task("after", 15, t => t with { DependsOn = [Id("big")] })
            .Plan();

        Assert.Contains(plan.Report.NotFitted, n => n.TaskId == Id("after") && n.Reason == NotFittedReason.WaitingOnDependency);
        Assert.Empty(plan.Slots("after"));
    }

    [Fact]
    public void A_dependency_cycle_does_not_hang()
    {
        var plan = new PlanBuilder()
            .Task("a", 30, t => t with { DependsOn = [Id("b")] })
            .Task("b", 30, t => t with { DependsOn = [Id("a")] })
            .Plan();

        Assert.Equal(2, plan.Blocks.Count);
    }

    [Fact]
    public void Nothing_is_placed_before_now()
    {
        var plan = new PlanBuilder().Now("10:40").Task("a", 30).Plan();

        Assert.Equal(["10:40–11:10"], plan.Slots("a"));
    }

    [Fact]
    public void The_same_inputs_give_the_same_plan_in_any_input_order()
    {
        PlanBuilder Build(bool reversed)
        {
            var b = new PlanBuilder(days: 2).Meeting("call", "13:00", "14:00", MeetingAudience.Client).Context("email", 10);
            var names = Enumerable.Range(0, 12).Select(i => $"t{i}").ToList();
            if (reversed)
            {
                names.Reverse();
            }

            foreach (var n in names)
            {
                var i = int.Parse(n[1..]);
                b.Task(n, 20 + i * 10, t => t with
                {
                    Rank = (i * 37) % 100,
                    Splittable = i % 2 == 0,
                    ContextId = i % 3 == 0 ? Id("email") : null,
                    CreatedAt = T("00:00").AddMinutes(i),
                });
            }

            return b;
        }

        var first = Build(false).Plan();
        var second = Build(true).Plan();

        Assert.Equal(first.Blocks.Select(b => (b.TaskId, b.Start, b.End)), second.Blocks.Select(b => (b.TaskId, b.Start, b.End)));
        Assert.Equal(first.Shoulders, second.Shoulders);
    }
}
