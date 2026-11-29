using Kept.Core.Intake;
using Kept.Core.Planning;

namespace Kept.Core.Tests.Intake;

/// <summary>The intake agent's deterministic rules: noise, the person's own rules, same work across providers, defaults and the AI reply.</summary>
public sealed class IntakeRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Maya = new("00000000-0000-0000-0000-000000000001");

    private static Signal S(SignalKind kind = SignalKind.Mention, string provider = "slack", SignalActor? actor = null, string? channel = "#sales",
        DateTimeOffset? at = null, bool resolved = false, string? url = null, string[]? related = null, string? thread = null, DateTimeOffset? due = null) => new()
    {
        Provider = provider,
        Kind = kind,
        ExternalId = Guid.NewGuid().ToString("N"),
        Title = "Pricing deck?",
        Actor = actor ?? new SignalActor("Dana", "dana@halden.example", "@dana"),
        Channel = channel,
        OccurredAt = at ?? Now.AddMinutes(-5),
        ResolvedInSource = resolved,
        Url = url,
        RelatedUrls = related ?? [],
        ThreadId = thread,
        DueAt = due,
    };

    public static TheoryData<string, Signal, string?> NoiseCases => new()
    {
        { "a person asking", S(), null },
        { "a bot", S(actor: new SignalActor("Jira Bot", Bot: true)), "noise:bot" },
        { "no-reply", S(provider: "gmail", actor: new SignalActor("Brightpath", "noreply@brightpath.example")), "noise:no-reply" },
        { "notifications+tag", S(actor: new SignalActor(null, "notifications+x@github.com")), "noise:no-reply" },
        { "my own message", S(actor: new SignalActor("Maya", "maya@halden.example")), "noise:self" },
        { "done already", S(resolved: true), "noise:resolved" },
        { "old history", S(at: Now.AddDays(-45)), "noise:stale" },
        { "old but due", S(at: Now.AddDays(-45), due: Now.AddDays(2)), null },
        { "a meeting is never noise", S(kind: SignalKind.Meeting, actor: new SignalActor("Bot", Bot: true)), null },
    };

    [Theory]
    [MemberData(nameof(NoiseCases))]
    public void Noise(string because, Signal signal, string? rule)
    {
        _ = because;
        Assert.Equal(rule, IntakeRules.Noise(signal, Now, ["maya@halden.example"])?.Rule);
    }

    [Fact]
    public void My_own_action_item_is_not_noise() =>
        Assert.Null(IntakeRules.Noise(S(kind: SignalKind.ActionItem, actor: new SignalActor("Maya", "maya@halden.example")), Now, ["maya@halden.example"]));

    private static IntakeRule Rule(string provider = "slack", SignalKind? kind = SignalKind.Mention, string? channel = null, string? actor = null, IntakeRuleAction action = IntakeRuleAction.Ignore) =>
        new() { UserId = Maya, Provider = provider, Kind = kind, Channel = channel, ActorKey = actor, Action = action, Description = "" };

    [Fact]
    public void A_rule_matches_its_channel_only()
    {
        var random = Rule(channel: "#random");
        Assert.Same(random, IntakeRules.Match([random], S(channel: "#Random")));
        Assert.Null(IntakeRules.Match([random], S(channel: "#sales")));
        Assert.Null(IntakeRules.Match([random], S(provider: "confluence", channel: "#random")));
        Assert.Null(IntakeRules.Match([random], S(kind: SignalKind.ActionItem, channel: "#random")));
    }

    [Fact]
    public void The_most_specific_rule_wins()
    {
        var allLater = Rule(kind: null, action: IntakeRuleAction.Later);
        var danaIgnore = Rule(actor: "dana@halden.example");
        Assert.Same(danaIgnore, IntakeRules.Match([allLater, danaIgnore], S()));
        Assert.Same(allLater, IntakeRules.Match([allLater, danaIgnore], S(actor: new SignalActor("Tom", "tom@halden.example"))));
    }

    [Fact]
    public void Feedback_makes_a_narrow_rule()
    {
        var withChannel = Stored(S(channel: "#random"));
        var rule = IntakeRules.RuleFrom(Maya, withChannel, IntakeRuleAction.Ignore);
        Assert.Equal(("slack", (SignalKind?)SignalKind.Mention, "#random", (string?)null), (rule.Provider, rule.Kind, rule.Channel, rule.ActorKey));
        Assert.Equal("Ignore Slack mentions in #random", rule.Description);

        var noChannel = Stored(S(provider: "gmail", kind: SignalKind.MessageAwaitingReply, channel: null));
        var bySender = IntakeRules.RuleFrom(Maya, noChannel, IntakeRuleAction.Later);
        Assert.Equal((null, "dana@halden.example"), (bySender.Channel, bySender.ActorKey));
        Assert.Equal("Plan for when there is room: Gmail messages from Dana", bySender.Description);

        var wide = IntakeRules.RuleFrom(Maya, withChannel, IntakeRuleAction.Ignore, IntakeRuleScope.Kind);
        Assert.Equal(((string?)null, (string?)null), (wide.Channel, wide.ActorKey));
    }

    private static IncomingSignal Stored(Signal s) => new()
    {
        Provider = s.Provider, Kind = s.Kind, ExternalId = s.ExternalId, Title = s.Title, Channel = s.Channel,
        ActorName = s.Actor?.Display, ActorKey = s.Actor?.Key,
    };

    // ---------- Same work ----------

    private static readonly DedupCandidate PricingPage = new(Guid.NewGuid(), "Update the pricing page",
        [new DedupSource("confluence", "page-123", "page-123", "https://halden.atlassian.net/wiki/spaces/SALES/pages/123/Pricing")]);

    private static readonly DedupCandidate SlackThread = new(Guid.NewGuid(), "Answer Dana about the deck",
        [new DedupSource("slack", "C1/1700.1", "C1/1700.0", "https://halden.slack.com/archives/C1/p1700")]);

    [Fact]
    public void A_slack_thread_linking_a_confluence_page_is_that_pages_work()
    {
        var signal = S(related: ["https://www.halden.atlassian.net/wiki/spaces/SALES/pages/123/Pricing/?utm_source=slack"]);
        Assert.Same(PricingPage, IntakeRules.SameLink(signal, [SlackThread, PricingPage]));
    }

    [Fact]
    public void A_page_whose_url_an_open_task_came_from_is_the_same_work()
    {
        var page = S(provider: "confluence", kind: SignalKind.ActionItem, url: "https://halden.atlassian.net/wiki/spaces/SALES/pages/123/Pricing");
        Assert.Same(PricingPage, IntakeRules.SameLink(page, [PricingPage]));
        Assert.Null(IntakeRules.SameLink(S(url: "https://halden.atlassian.net/wiki/spaces/SALES/pages/999/Other"), [PricingPage]));
    }

    [Fact]
    public void A_second_message_in_the_thread_is_the_same_task_but_only_for_the_same_provider()
    {
        Assert.Same(SlackThread, IntakeRules.SameThread(S(thread: "C1/1700.0"), [PricingPage, SlackThread]));
        Assert.Null(IntakeRules.SameThread(S(provider: "gmail", thread: "C1/1700.0"), [SlackThread]));
        Assert.Null(IntakeRules.SameThread(S(thread: null), [SlackThread]));
    }

    [Theory]
    [InlineData("https://WWW.Example.com/a/b/", "https://example.com/a/b")]
    [InlineData("http://example.com/a?utm_medium=x&b=2&a=1", "https://example.com/a?a=1&b=2")]
    [InlineData("https://mail.google.com/mail/u/0/#all/t-1", "https://mail.google.com/mail/u/0#all/t-1")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("not a url", null)]
    public void Urls_are_compared_by_what_identifies_the_page(string url, string? normalized) =>
        Assert.Equal(normalized, IntakeRules.NormalizeUrl(url));

    // ---------- Defaults and words ----------

    [Fact]
    public void Defaults_follow_the_kind_and_the_sources_urgency()
    {
        Assert.Equal(new WorkDefaults(10, 10, Horizon.ThisWeek, 55, false, TimeClass.Flexible), IntakeRules.Defaults(SignalKind.Mention, SignalUrgency.Normal, null));
        Assert.Equal(new WorkDefaults(60, 30, Horizon.Today, 70, true, TimeClass.DeadlineBound), IntakeRules.Defaults(SignalKind.AssignedIssue, SignalUrgency.High, Now));
        Assert.Equal(Horizon.WhenThereIsRoom, IntakeRules.Defaults(SignalKind.ReviewRequest, SignalUrgency.Low, null).Horizon);
        Assert.Equal((Horizon.WhenThereIsRoom, 30), (IntakeRules.Later(IntakeRules.Defaults(SignalKind.Signup, SignalUrgency.Normal, null)) is var l ? (l.Horizon, l.Rank) : default));
    }

    [Fact]
    public void The_reason_is_one_line_in_the_persons_language()
    {
        Assert.Equal("Mention from Dana in #sales; needs your reply; about 10 min", IntakeRules.Reason("en", S(), 10));
        Assert.Equal("אזכור מ-Dana ב-#sales; מחכה לתשובה שלך; בערך 10 דק׳", IntakeRules.Reason("he", S(), 10));
    }

    // ---------- The AI reply ----------

    private static readonly Guid Deck = Guid.NewGuid();
    private static readonly Dictionary<string, Guid> Aliases = new() { ["t1"] = Deck };

    [Fact]
    public void The_ai_reply_is_read_from_fenced_json()
    {
        var reply = IntakeAiReply.Parse("""
            ```json
            {"needsAction":true,"why":"Mention from Dana asking for the pricing deck; needs your reply; about 15 min","title":"Send Dana the pricing deck",
             "effortMinutes":15,"minBlockMinutes":10,"dueAt":"2026-12-04T17:00:00+01:00","urgency":"high","context":"Email","sameAs":"t1"}
            ```
            """, Aliases);
        Assert.NotNull(reply);
        Assert.Equal((true, "Send Dana the pricing deck", 15, 10, SignalUrgency.High, "Email", (Guid?)Deck),
            (reply.NeedsAction, reply.Title, reply.EffortMinutes, reply.MinBlockMinutes, reply.Urgency, reply.Context, reply.SameAsWorkItemId));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 16, 0, 0, TimeSpan.Zero), reply.DueAt);
    }

    [Theory]
    [InlineData("no json here")]
    [InlineData("{\"why\":\"missing the decision\"}")]
    [InlineData("{\"needsAction\":\"yes\"}")]
    [InlineData("{broken")]
    public void An_unreadable_reply_is_no_decision(string text) => Assert.Null(IntakeAiReply.Parse(text, Aliases));

    [Fact]
    public void The_ai_can_only_point_at_work_it_was_shown_and_values_stay_in_range()
    {
        var reply = IntakeAiReply.Parse($$"""{"needsAction":true,"sameAs":"{{Guid.NewGuid()}}","effortMinutes":999999,"minBlockMinutes":-5,"urgency":"panic"}""", Aliases)!;
        Assert.Equal(((Guid?)null, (int?)7 * 24 * 60, (int?)null, (SignalUrgency?)null), (reply.SameAsWorkItemId, reply.EffortMinutes, reply.MinBlockMinutes, reply.Urgency));
    }
}
