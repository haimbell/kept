using Kept.Core.Integrations;
using Kept.Core.Policies;

namespace Kept.Core.Tests.Policies;

/// <summary>When a mailbox thread is waiting for our reply, and which policy it falls under.</summary>
public sealed class MailThreadTests
{
    private const string Me = "maya@halden.example";
    private static readonly HashSet<string> Ours = ["halden.example"];
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static MailMessage From(string from, int minutes, string to = Me, string? cc = null, bool automated = false) =>
        new($"m{minutes}", T0.AddMinutes(minutes), MailAddress.Parse(from), MailAddress.ParseList(to), MailAddress.ParseList(cc), "Renewal", $"<m{minutes}@x>", automated);

    private static bool IsClient(string email) => email.EndsWith("@brightpath.example", StringComparison.Ordinal);

    [Fact]
    public void A_client_message_to_me_is_waiting_since_the_first_unanswered_one()
    {
        var state = MailThreads.Evaluate([From("Adèle Martin <adele@brightpath.example>", 0), From("adele@brightpath.example", 30)], Me, Ours, IsClient);
        Assert.True(state.Waiting);
        Assert.Equal("m0", state.WaitingSince!.Id);
        Assert.Equal("Adèle", state.WaitingSince.From.FirstName);
    }

    [Fact]
    public void Our_reply_ends_the_wait_and_is_reported()
    {
        var state = MailThreads.Evaluate([From("adele@brightpath.example", 0), From(Me, 40, to: "adele@brightpath.example")], Me, Ours, IsClient);
        Assert.False(state.Waiting);
        Assert.Equal("m40", state.LastReply!.Id);
    }

    [Fact]
    public void A_colleague_replying_counts_as_ours() =>
        Assert.False(MailThreads.Evaluate([From("adele@brightpath.example", 0), From("tom@halden.example", 10, to: "adele@brightpath.example")], Me, Ours, IsClient).Waiting);

    [Fact]
    public void Cc_only_automated_and_non_client_mail_never_wait()
    {
        Assert.False(MailThreads.Evaluate([From("adele@brightpath.example", 0, to: "dana@halden.example", cc: Me)], Me, Ours, IsClient).Waiting);
        Assert.False(MailThreads.Evaluate([From("noreply@brightpath.example", 0, automated: true)], Me, Ours, IsClient).Waiting);
        Assert.False(MailThreads.Evaluate([From("friend@gmail.com", 0)], Me, Ours, IsClient).Waiting);
    }

    [Fact]
    public void A_new_client_message_after_our_reply_waits_again()
    {
        var state = MailThreads.Evaluate([From("adele@brightpath.example", 0), From(Me, 10, to: "adele@brightpath.example"), From("adele@brightpath.example", 60)], Me, Ours, IsClient);
        Assert.True(state.Waiting);
        Assert.Equal("m60", state.WaitingSince!.Id);
    }

    [Theory]
    [InlineData("noreply@x.com", null, null, null, true)]
    [InlineData("no-reply@x.com", null, null, null, true)]
    [InlineData("adele@x.com", "bulk", null, null, true)]
    [InlineData("adele@x.com", null, "<mailto:u@x.com>", null, true)]
    [InlineData("adele@x.com", null, null, "auto-replied", true)]
    [InlineData("adele@x.com", null, null, "no", false)]
    [InlineData("adele@x.com", null, null, null, false)]
    public void Spots_automated_mail(string from, string? precedence, string? unsubscribe, string? autoSubmitted, bool automated) =>
        Assert.Equal(automated, MailThreads.LooksAutomated(from, precedence, unsubscribe, autoSubmitted));

    [Fact]
    public void Parses_address_lists_with_quoted_commas() =>
        Assert.Equal(["a@x.com", "b@y.com"], MailAddress.ParseList("\"Martin, Adèle\" <A@x.com>, b@y.com"));

    [Fact]
    public void A_policy_for_the_tier_beats_one_for_all_clients_and_filters_catch_non_clients()
    {
        var key = new ResponsePolicy { Name = "Key", Status = PolicyStatus.On, ClientTier = "Key account", TargetMinutes = 60, DeadlineMinutes = 240 };
        var standard = new ResponsePolicy { Name = "Standard", Status = PolicyStatus.On, TargetMinutes = 240, DeadlineMinutes = 1440 };
        var partners = new ResponsePolicy { Name = "Partners", Status = PolicyStatus.On, SenderFilters = ["partners.example"], TargetMinutes = 120, DeadlineMinutes = 480 };
        var off = new ResponsePolicy { Name = "Off", Status = PolicyStatus.Off, ClientTier = "Standard", TargetMinutes = 1, DeadlineMinutes = 1 };
        ResponsePolicy[] all = [standard, key, partners, off];

        Assert.Same(key, PolicyMatch.ForSender(all, "adele@brightpath.example", "Key account", true, null));
        Assert.Same(standard, PolicyMatch.ForSender(all, "pieter@northwind.example", "Standard", true, null));
        Assert.Same(partners, PolicyMatch.ForSender(all, "x@eu.partners.example", null, false, null));
        Assert.Null(PolicyMatch.ForSender(all, "friend@gmail.com", null, false, null));
        // A shared inbox only matches shared-inbox policies.
        Assert.Null(PolicyMatch.ForSender(all, "adele@brightpath.example", "Key account", true, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("New signup outreach", "new-signup-outreach")]
    [InlineData("Client email · key accounts", "client-email-key-accounts")]
    [InlineData("  ", "policy")]
    public void Slugs_policy_names(string name, string slug) => Assert.Equal(slug, PolicyMatch.Slug(name));
}
