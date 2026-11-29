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
        var c = CheckInService.Detect(Plan, running == "A" ? A : null, T(now));
        Assert.Equal(expected, c?.Kind);
    }

    [Fact]
    public void Running_over_proposes_a_round_time_a_quarter_hour_on()
    {
        var late = CheckInService.Detect(Plan, A, T("11:06"))!;
        Assert.Equal((B, T("11:25")), (late.Next!.Value, late.Proposed!.Value));
        Assert.StartsWith($"late:{A:N}:{B:N}:", late.Key, StringComparison.Ordinal);
        // Without a block, a running task is never asked about; a different block starting is.
        Assert.Null(CheckInService.Detect([], A, T("11:06")));
        Assert.Equal(B, CheckInService.Detect([Plan[1]], A, T("11:01"))!.Task);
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
