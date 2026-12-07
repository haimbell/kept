using System.Text;
using Kept.Api.Notifications;
using Kept.Api.Sources.Slack;
using Kept.Core.Notifications;

namespace Kept.Api.Tests.Notifications;

/// <summary>The check-in rules on their own: what is asked when, and what a Slack click carries.</summary>
public sealed class CheckInRulesTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private static DateTimeOffset T(string hhmm) => Day.Add(TimeSpan.Parse(hhmm));

    private static readonly PlannedSpan[] Plan =
    [
        new(A, "Acme renewal prep", T("10:00"), T("11:00")),
        new(B, "Globex reply", T("11:00"), T("11:30")),
    ];

    [Theory]
    [InlineData("09:59", null, null)]
    [InlineData("10:00", null, CheckInKind.Start)]
    [InlineData("10:09", null, CheckInKind.Start)]
    [InlineData("10:10", null, null)] // past the start grace: not asked late
    [InlineData("10:30", "A", null)] // under way
    [InlineData("11:00", "A", CheckInKind.End)]
    [InlineData("11:04", "A", CheckInKind.End)]
    [InlineData("11:05", "A", CheckInKind.Late)] // still going, Globex due
    [InlineData("11:29", "A", CheckInKind.Late)]
    [InlineData("11:31", "A", null)] // Globex's slot is over and the "done?" grace too: nothing left to ask
    [InlineData("11:00", null, CheckInKind.Start)] // A never started: Globex's start
    public void Asks_by_the_plan_and_the_running_clock(string now, string? running, CheckInKind? expected)
    {
        var c = CheckInService.Detect(Plan, running == "A" ? Run(A, "10:00", 60) : null, T(now));
        Assert.Equal(expected, c?.Kind);
    }

    /// <summary>A clock on <paramref name="task"/> running since <paramref name="since"/>, its estimate <paramref name="minutes"/> long.</summary>
    private static RunningClock Run(Guid task, string since, int minutes) => new(task, "Acme renewal prep", T(since), T(since).AddMinutes(minutes));

    [Fact]
    public void Running_over_proposes_a_round_time_a_quarter_hour_on()
    {
        var late = CheckInService.Detect(Plan, Run(A, "10:00", 60), T("11:06"))!;
        Assert.Equal((B, T("11:25")), (late.Next!.Value, late.Proposed!.Value));
        Assert.StartsWith($"late:{A:N}:{B:N}:", late.Key, StringComparison.Ordinal);
        // A different block starting while the run is still within its estimate is asked about.
        Assert.Equal(B, CheckInService.Detect([Plan[1]], Run(A, "10:30", 60), T("11:01"))!.Task);
    }

    [Theory]
    [InlineData("10:20", null)] // within its estimate
    [InlineData("10:25", CheckInKind.End)] // the estimate ran out
    [InlineData("13:00", CheckInKind.End)] // and later still: there's no grace, only "once per run"
    public void Started_outside_any_block_it_is_asked_when_the_estimate_runs_out(string now, CheckInKind? expected)
    {
        var c = CheckInService.Detect([], Run(A, "10:05", 20), T(now));
        Assert.Equal(expected, c?.Kind);
    }

    [Fact]
    public void Asked_by_the_clock_once_per_run_from_when_it_started()
    {
        var c = CheckInService.Detect([], Run(A, "10:05", 20), T("10:30"))!;
        Assert.Equal((A, T("10:05"), T("10:25")), (c.Task, c.Start, c.End));
        Assert.Equal(c.Key, CheckInService.Detect([], Run(A, "10:05", 20), T("11:30"))!.Key); // same run, same question
        Assert.NotEqual(c.Key, CheckInService.Detect([], Run(A, "12:00", 5), T("12:10"))!.Key); // started again: a new run
        Assert.StartsWith("run:", c.Key, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_that_ended_before_the_run_started_is_not_its_block()
    {
        // Yesterday's-style case: planned 10:00–11:00, started at 11:20 with 20 min left. The old block says nothing about it:
        // no "done?" the moment it starts, and asked when the estimate runs out.
        Assert.Null(CheckInService.Detect(Plan[..1], Run(A, "11:20", 20), T("11:25")));
        Assert.Equal(CheckInKind.End, CheckInService.Detect(Plan[..1], Run(A, "11:20", 20), T("11:41"))?.Kind);
    }

    [Fact]
    public void A_run_on_another_day_than_its_block_is_asked_by_the_clock()
    {
        // The block was the day before (out of the three hours the spans cover), so the clock decides.
        var nextDay = T("10:00").AddDays(1);
        var clock = new RunningClock(A, "Acme renewal prep", nextDay, nextDay.AddMinutes(20));
        Assert.Null(CheckInService.Detect([], clock, nextDay.AddMinutes(19)));
        Assert.Equal(CheckInKind.End, CheckInService.Detect([], clock, nextDay.AddMinutes(21))?.Kind);
    }

    [Fact]
    public void Each_kind_has_its_own_answers()
    {
        Assert.True(CheckInService.IsAnswer(CheckInKind.Start, "later15"));
        Assert.False(CheckInService.IsAnswer(CheckInKind.Start, "done"));
        Assert.True(CheckInService.IsAnswer(CheckInKind.End, "more30"));
        Assert.True(CheckInService.IsAnswer(CheckInKind.Late, "push"));
        Assert.False(CheckInService.IsAnswer(CheckInKind.Late, "pick")); // a link, not an answer
    }

    private static byte[] Form(string json) => Encoding.UTF8.GetBytes("payload=" + Uri.EscapeDataString(json));

    [Fact]
    public void A_slack_click_carries_who_which_answer_and_the_token()
    {
        var click = SlackInteractivityModule.Parse(Form("""{"type":"block_actions","user":{"id":"U1","team_id":"T1"},"team":{"id":"T1"},"actions":[{"action_id":"kept:done","value":"tok"}]}"""));
        Assert.Equal(new SlackInteractivityModule.Click("U1", "T1", "done", "tok"), click);
        // The link button, other apps' actions, other payload types and junk are not answers.
        Assert.Null(SlackInteractivityModule.Parse(Form("""{"type":"block_actions","user":{"id":"U1"},"team":{"id":"T1"},"actions":[{"action_id":"kept:open"}]}""")));
        Assert.Null(SlackInteractivityModule.Parse(Form("""{"type":"block_actions","user":{"id":"U1"},"team":{"id":"T1"},"actions":[{"action_id":"other","value":"x"}]}""")));
        Assert.Null(SlackInteractivityModule.Parse(Form("""{"type":"view_submission","user":{"id":"U1"}}""")));
        Assert.Null(SlackInteractivityModule.Parse(Form("not json")));
        Assert.Null(SlackInteractivityModule.Parse(Encoding.UTF8.GetBytes("nothing=here")));
    }

    [Fact]
    public void The_push_carries_the_token_and_the_buttons_as_the_service_worker_reads_them()
    {
        var payload = new PushPayload("Running over — push Globex reply to 11:25?", "Acme renewal prep was planned until 11:00", "/today?task=b", "kept-checkin", NotificationType.CheckIn)
        {
            Token = "tok",
            Actions = [new PushAction("push", "Yes"), new PushAction("pick", "Pick another time", "/today?task=b")],
        };
        using var json = System.Text.Json.JsonDocument.Parse(WebPushSender.Serialize(payload));
        var root = json.RootElement;
        Assert.Equal("CheckIn", root.GetProperty("type").GetString());
        Assert.Equal("tok", root.GetProperty("token").GetString());
        Assert.Equal("""[{"action":"push","title":"Yes"},{"action":"pick","title":"Pick another time","open":"/today?task=b"}]""", root.GetProperty("actions").GetRawText());

        // An ordinary push has neither.
        using var plain = System.Text.Json.JsonDocument.Parse(WebPushSender.Serialize(new PushPayload("Act now · X", "Due 14:00", "/today", "kept-act-x", NotificationType.ActNow)));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, plain.RootElement.GetProperty("actions").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, plain.RootElement.GetProperty("token").ValueKind);
    }
}
