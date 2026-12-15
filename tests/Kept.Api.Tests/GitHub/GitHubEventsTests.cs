using System.Text.Json;
using Kept.Api.Sources.GitHub;
using Kept.Core.Intake;

namespace Kept.Api.Tests.GitHub;

/// <summary>The pure webhook mapping and mention parsing: what each delivery means, before anyone is matched.</summary>
public sealed class GitHubEventsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<GitHubEffect> Map(string eventName, object payload) =>
        GitHubEvents.Map(eventName, JsonSerializer.SerializeToElement(payload), Now);

    private static readonly object Repo = GitHubHost.Repo("Halden/Billing");
    private static readonly GitHubUser Dana = new(1, "dana-gh");
    private static readonly GitHubUser Maya = new(2, "maya-gh");

    private static object Issue(bool pr = false, string state = "open", string? body = null, string? stateReason = null, bool merged = true) => new
    {
        number = 5, title = "Fix VAT", html_url = $"https://github.com/halden/billing/{(pr ? "pull" : "issues")}/5", state, body,
        user = GitHubHost.User(Dana), updated_at = Now.AddMinutes(-1), created_at = Now.AddHours(-1),
        merged_at = state == "closed" && pr && merged ? Now : (DateTimeOffset?)null, state_reason = stateReason,
    };

    [Theory]
    [InlineData("issues", null, true, "completed", true)]
    [InlineData("issues", "completed", true, "completed", true)]
    [InlineData("issues", "not_planned", true, "not_planned", false)]
    [InlineData("issues", "duplicate", true, "duplicate", false)]
    [InlineData("pull_request", null, true, "merged", true)]
    [InlineData("pull_request", null, false, "unmerged", false)]
    public void A_close_says_how_it_left_and_only_merged_or_completed_is_finished(string eventName, string? stateReason, bool merged, string closedAs, bool finished)
    {
        var pr = eventName == "pull_request";
        var payload = pr
            ? (object)new { action = "closed", pull_request = Issue(pr: true, state: "closed", merged: merged), sender = GitHubHost.User(Dana), repository = Repo }
            : new { action = "closed", issue = Issue(state: "closed", stateReason: stateReason), sender = GitHubHost.User(Dana), repository = Repo };
        var closed = Assert.IsType<GitHubResolveThread>(Assert.Single(Map(eventName, payload)));
        Assert.Equal((closedAs, finished), (closed.ClosedAs, GitHubSignals.Finished(closed.ClosedAs)));

        // A signal resolved by it is settled in GitHub (Kept closes the task) only when the work is finished.
        var signal = GitHubSignals.Resolved(GitHubSignals.Assigned(GitHubJson.Issue(JsonSerializer.SerializeToElement(Issue(pr, "closed", stateReason: stateReason, merged: merged)), JsonSerializer.SerializeToElement(Repo))!, null, Now), Now, null, closed.ClosedAs);
        Assert.Equal((true, finished, closedAs), (signal.ResolvedInSource, signal.SettledInSource, signal.Hints[SignalHints.ClosedAs]));
        // Reviewed, unassigned, answered: only the person's part is done, never settled.
        Assert.False(GitHubSignals.Resolved(signal with { SettledInSource = false }, Now, null).SettledInSource);
    }

    [Fact]
    public void Assigned_and_review_requested_emit_for_the_person_named()
    {
        var assigned = Assert.IsType<GitHubEmit>(Assert.Single(Map("issues", new { action = "assigned", issue = Issue(), assignee = GitHubHost.User(Maya), sender = GitHubHost.User(Dana), repository = Repo })));
        Assert.Equal((2L, "maya-gh"), (assigned.Target.Id, assigned.Target.Login));
        Assert.Equal((SignalKind.AssignedIssue, "assigned:halden/billing#5", "halden/billing#5"), (assigned.Signal.Kind, assigned.Signal.ExternalId, assigned.Signal.ThreadId));

        var review = Assert.IsType<GitHubEmit>(Assert.Single(Map("pull_request", new { action = "review_requested", pull_request = Issue(pr: true), requested_reviewer = GitHubHost.User(Maya), sender = GitHubHost.User(Dana), repository = Repo })));
        Assert.Equal((SignalKind.ReviewRequest, "review:halden/billing#5"), (review.Signal.Kind, review.Signal.ExternalId));
        // A team review request names no person: nothing.
        Assert.Empty(Map("pull_request", new { action = "review_requested", pull_request = Issue(pr: true), requested_team = new { slug = "sales" }, repository = Repo }));
    }

    [Fact]
    public void A_comment_mentions_everyone_but_its_author_and_answers_the_authors_own_mentions()
    {
        var effects = Map("issue_comment", new
        {
            action = "created", issue = Issue(), repository = Repo,
            comment = new { id = 9L, html_url = "https://github.com/halden/billing/issues/5#issuecomment-9", body = "@maya-gh and @Dana-GH, see dana@example.com and `@code`", user = GitHubHost.User(Dana), created_at = Now },
        });
        var emit = Assert.Single(effects.OfType<GitHubEmit>());
        Assert.Equal(("maya-gh", (long?)null), (emit.Target.Login, emit.Target.Id));
        Assert.Equal((SignalKind.Mention, "mention:halden/billing#5:c9"), (emit.Signal.Kind, emit.Signal.ExternalId));
        Assert.Equal("dana-gh", Assert.Single(effects.OfType<GitHubAnswered>()).Target.Login);
    }

    [Fact]
    public void Closed_merged_and_submitted_reviews_resolve_and_unknown_events_map_to_nothing()
    {
        var closed = Assert.IsType<GitHubResolveThread>(Assert.Single(Map("pull_request", new { action = "closed", pull_request = Issue(pr: true, state: "closed"), sender = GitHubHost.User(Dana), repository = Repo })));
        Assert.Equal(("halden/billing#5", Now, "merged"), (closed.Thread, closed.At, closed.ClosedAs));

        var submitted = Map("pull_request_review", new
        {
            action = "submitted", pull_request = Issue(pr: true), repository = Repo,
            review = new { id = 3L, body = "LGTM", state = "approved", user = GitHubHost.User(Maya), submitted_at = Now },
        });
        var resolve = Assert.Single(submitted.OfType<GitHubResolve>());
        Assert.Equal((2L, "review:halden/billing#5"), (resolve.Target.Id, resolve.ExternalId));

        var unassigned = Assert.IsType<GitHubResolve>(Assert.Single(Map("issues", new { action = "unassigned", issue = Issue(), assignee = GitHubHost.User(Maya), repository = Repo })));
        Assert.Equal("assigned:halden/billing#5", unassigned.ExternalId);

        Assert.Empty(Map("issues", new { action = "labeled", issue = Issue(), repository = Repo }));
        Assert.Empty(Map("push", new { @ref = "refs/heads/main", repository = Repo }));
        Assert.Empty(Map("star", new { action = "created", repository = Repo }));
    }

    [Fact]
    public void Mentions_skip_code_quotes_and_emails_and_snippets_stay_short()
    {
        Assert.Equal(["maya-gh", "tom"], GitHubText.Mentions("Hi @maya-gh and @Tom!\n> @quoted\n```\n@fenced\n```\nmail me@acme.com, `@inline`, halden/@team"));
        var snippet = GitHubText.Snippet(new string('a', 400) + " [link](https://x)")!;
        Assert.True(snippet.Length <= 280);
        Assert.Equal("see the doc now", GitHubText.Snippet("see **the** [doc](https://x.example) now"));
    }
}
