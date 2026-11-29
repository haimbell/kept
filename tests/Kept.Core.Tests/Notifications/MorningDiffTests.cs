using Kept.Core.Notifications;

namespace Kept.Core.Tests.Notifications;

/// <summary>The morning message's change detection: only today, only what differs from what the person last saw.</summary>
public sealed class MorningDiffTests
{
    private static readonly TimeZoneInfo Jerusalem = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
    private static readonly DateOnly Today = new(2026, 12, 3);

    /// <summary>Jerusalem local time (UTC+2 in December).</summary>
    private static DateTimeOffset L(int day, string hhmm) => new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(2)).Add(TimeSpan.Parse(hhmm));

    private static PlanEntry Task(string key, string title, DateTimeOffset? start, DateTimeOffset? due = null, string? source = null) =>
        new() { Key = $"t:{key}", Title = title, Start = start, Due = due, Source = source };

    private static PlanEntry Meeting(string key, string title, DateTimeOffset start) => new() { Key = $"e:{key}", Title = title, Start = start, Meeting = true };

    private static List<PlanChange> Diff(List<PlanEntry>? before, List<PlanEntry> now) => MorningDiff.Compute(before, now, Today, Jerusalem);

    [Fact]
    public void Nothing_changed_and_no_snapshot_mean_no_changes()
    {
        List<PlanEntry> plan = [Meeting("1", "Standup", L(3, "09:00")), Task("a", "Acme renewal prep", L(3, "09:30"))];
        Assert.Empty(Diff(plan, plan));
        Assert.Empty(Diff(null, plan));
    }

    [Fact]
    public void A_block_or_meeting_at_another_time_today_moved()
    {
        var changes = Diff(
            [Task("a", "Acme renewal", L(3, "10:00")), Meeting("1", "Globex call", L(3, "11:00"))],
            [Task("a", "Acme renewal", L(3, "14:00")), Meeting("1", "Globex call", L(3, "11:00"))]);
        Assert.Equal([new PlanChange(PlanChangeKind.Moved, "Acme renewal", L(3, "14:00"), null)], changes);
    }

    [Fact]
    public void New_tasks_group_by_source_and_new_due_today_stands_alone()
    {
        var changes = Diff(
            [Task("a", "Acme renewal", L(3, "10:00"))],
            [
                Task("a", "Acme renewal", L(3, "14:00")),
                Task("b", "Reply to Lina", L(3, "11:00"), source: "gmail"),
                Task("c", "Invoice question", L(3, "15:00"), source: "gmail"),
                Task("d", "Globex reply", L(3, "12:00"), due: L(3, "16:00"), source: "gmail"),
                Task("e", "Next week's thing", L(8, "10:00"), source: "gmail"),
            ]);
        Assert.Equal(
            [
                new PlanChange(PlanChangeKind.Moved, "Acme renewal", L(3, "14:00"), null),
                new PlanChange(PlanChangeKind.New, "Reply to Lina", L(3, "11:00"), "gmail", 2),
                new PlanChange(PlanChangeKind.Due, "Globex reply", L(3, "16:00"), "gmail"),
            ],
            changes);
    }

    [Fact]
    public void A_cancelled_meeting_and_a_task_pushed_to_another_day_are_reported_but_a_done_task_is_not()
    {
        var changes = Diff(
            [Meeting("1", "Halden sync", L(3, "13:00")), Task("a", "Pricing research", L(3, "10:00")), Task("b", "Done already", L(3, "11:00"))],
            [Task("a", "Pricing research", L(4, "10:00"))]);
        Assert.Equal(
            [
                new PlanChange(PlanChangeKind.Cancelled, "Halden sync", L(3, "13:00"), null),
                new PlanChange(PlanChangeKind.MovedAway, "Pricing research", L(4, "10:00"), null),
            ],
            changes);
    }

    [Fact]
    public void Work_the_snapshot_had_no_time_for_is_not_news_when_it_lands_today()
    {
        // Planned beyond the snapshot's week (no start then): landing today is the plan working, not a change.
        Assert.Empty(Diff([Task("a", "Quarterly report", null)], [Task("a", "Quarterly report", L(3, "09:00"))]));
    }

    [Fact]
    public void Today_is_the_person_s_local_day()
    {
        // 23:30 in Jerusalem on the 2nd is 21:30 UTC: yesterday there, so not on today's plan.
        Assert.Empty(Diff([], [Meeting("1", "Late call", L(2, "23:30"))]));
        Assert.Single(Diff([], [Meeting("1", "Early call", L(3, "00:30"))]));
    }

    [Fact]
    public void The_first_block_is_the_first_thing_still_ahead_today()
    {
        List<PlanEntry> plan = [Task("a", "Acme renewal prep", L(3, "09:30")), Meeting("1", "Standup", L(3, "11:00")), Task("b", "Tomorrow", L(4, "09:00"))];
        Assert.Equal("Acme renewal prep", MorningDiff.First(plan, Today, Jerusalem, L(3, "09:00"))?.Title);
        Assert.Null(MorningDiff.First([Task("b", "Tomorrow", L(4, "09:00"))], Today, Jerusalem, L(3, "09:00")));
    }
}
