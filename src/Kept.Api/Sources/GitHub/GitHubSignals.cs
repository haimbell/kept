using Kept.Core.Intake;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The signals GitHub work becomes, the same from a webhook and from polling, so both land on the same stored signal:
/// an issue or PR assigned to the person, a review asked of them, an @mention in a description, comment or review.
/// Only the link, who, when and one line of at most 280 characters; never a body.
/// </summary>
public static class GitHubSignals
{
    public static SignalActor Actor(GitHubUser u) => new(u.Name is { Length: > 0 } n ? n : u.Login, null, u.Login, u.Bot);

    private static string Title(GitHubIssue i) => string.IsNullOrWhiteSpace(i.Title) ? (i.PullRequest ? $"Pull request #{i.Number}" : $"Issue #{i.Number}") : i.Title.Trim();

    private static string Ref(GitHubIssue i) => $"{i.Repo}#{i.Number}";

    public static Signal Assigned(GitHubIssue i, GitHubUser? by, DateTimeOffset at) => new()
    {
        Provider = SignalProviders.GitHub,
        Kind = SignalKind.AssignedIssue,
        ExternalId = GitHubIds.AssignedId(i.Thread),
        ThreadId = i.Thread,
        Url = i.Url,
        Title = GitHubText.Clip(Title(i), 300),
        ActionTitle = GitHubText.Clip($"{Title(i)} · {Ref(i)}", 300),
        Snippet = GitHubText.Clip(by is null
            ? $"{(i.PullRequest ? "Pull request" : "Issue")} {Ref(i)} is assigned to you"
            : $"{Actor(by).Display} assigned you {(i.PullRequest ? "pull request" : "issue")} {Ref(i)}", GitHubText.MaxSnippet),
        Actor = by is null ? null : Actor(by),
        Channel = i.Repo,
        OccurredAt = at,
        LastActivityAt = i.UpdatedAt > at ? i.UpdatedAt : at,
    };

    public static Signal ReviewRequested(GitHubIssue pr, GitHubUser? by, DateTimeOffset at) => new()
    {
        Provider = SignalProviders.GitHub,
        Kind = SignalKind.ReviewRequest,
        ExternalId = GitHubIds.ReviewId(pr.Thread),
        ThreadId = pr.Thread,
        Url = pr.Url,
        Title = GitHubText.Clip(Title(pr), 300),
        ActionTitle = GitHubText.Clip($"Review PR #{pr.Number} · {Title(pr)}", 300),
        Snippet = GitHubText.Clip($"{(by is null ? "Someone" : Actor(by).Display)} asked for your review on {Ref(pr)}", GitHubText.MaxSnippet),
        Actor = by is null ? null : Actor(by),
        Channel = pr.Repo,
        OccurredAt = at,
        LastActivityAt = pr.UpdatedAt > at ? pr.UpdatedAt : at,
    };

    /// <param name="where">"comment", "review", "description".</param>
    public static Signal Mention(GitHubIssue i, string externalId, GitHubUser author, string? body, string? url, DateTimeOffset at) => new()
    {
        Provider = SignalProviders.GitHub,
        Kind = SignalKind.Mention,
        ExternalId = externalId,
        ThreadId = i.Thread,
        Url = i.Url,
        RelatedUrls = url is { Length: > 0 } u && u != i.Url ? [u] : [],
        Title = GitHubText.Clip(Title(i), 300),
        ActionTitle = GitHubText.Clip($"Reply to {Actor(author).Display} · {Title(i)}", 300),
        Snippet = GitHubText.Snippet(body) is { } s
            ? GitHubText.Clip($"{Actor(author).Display} mentioned you: {s}", GitHubText.MaxSnippet)
            : GitHubText.Clip($"{Actor(author).Display} mentioned you in {Ref(i)}", GitHubText.MaxSnippet),
        Actor = Actor(author),
        Channel = i.Repo,
        OccurredAt = at,
        LastActivityAt = at,
    };

    /// <summary>
    /// The same signal, done in GitHub (closed, merged, reviewed, unassigned, answered): Kept suggests done. When the issue
    /// or PR itself left as finished work (<see cref="Finished"/>), GitHub settles it and Kept closes the task itself (#192).
    /// </summary>
    /// <param name="closedAs">How the issue or PR itself left (<see cref="ClosedAs(GitHubIssue)"/>); null when only the person's part is done.</param>
    public static Signal Resolved(Signal s, DateTimeOffset at, SignalActor? by, string? closedAs = null) => s with
    {
        ResolvedInSource = true, ResolvedAt = at, ResolvedBy = by, SettledInSource = Finished(closedAs),
        Hints = closedAs is null ? s.Hints : new Dictionary<string, string>(s.Hints) { [SignalHints.ClosedAs] = closedAs },
    };

    /// <summary>A PR that merged.</summary>
    public const string Merged = "merged";

    /// <summary>An issue closed as completed, or with no reason (GitHub's default).</summary>
    public const string Completed = "completed";

    /// <summary>A PR closed without merging.</summary>
    public const string Unmerged = "unmerged";

    /// <summary>From before #192: closed, but how (completed or not planned) wasn't kept. Polling asks GitHub once.</summary>
    public const string Closed = "closed";

    /// <summary>
    /// How the issue or PR left, for <see cref="SignalHints.ClosedAs"/>: merged, unmerged (a PR closed without merging), or
    /// the issue's own reason: completed (also when GitHub gives none), not_planned, duplicate.
    /// </summary>
    public static string ClosedAs(GitHubIssue i) => i.Merged ? Merged : i.PullRequest ? Unmerged : i.StateReason is { Length: > 0 } why ? why : Completed;

    /// <summary>Finished work, by GitHub's word: merged, or completed. Anything else is the person's to decide.</summary>
    public static bool Finished(string? closedAs) => closedAs is Merged or Completed;

    /// <summary>
    /// A task tied to the issue or PR by a link made in Kept (an agent, add_task, an agent's PR), with no signal of its
    /// own on it: the issue or PR left. Born resolved. Merged or completed, Kept closes the task (#192); not planned, a
    /// duplicate or closed unmerged, Kept suggests done and the person decides. Never by what an agent says, only by GitHub.
    /// </summary>
    public static Signal Done(Guid ownerId, string thread, string? url, string title, DateTimeOffset at, SignalActor? by, string closedAs)
    {
        var hash = thread.LastIndexOf('#');
        var repo = hash > 0 ? thread[..hash] : thread;
        return new Signal
        {
            UserId = ownerId,
            Provider = SignalProviders.GitHub,
            Kind = SignalKind.Other,
            ExternalId = GitHubLinkedWork.LinkedId(thread),
            ThreadId = thread,
            Url = url ?? $"https://github.com/{repo}/issues/{thread[(hash + 1)..]}",
            Title = GitHubText.Clip(string.IsNullOrWhiteSpace(title) ? thread : title.Trim(), 300),
            Snippet = GitHubText.Clip(closedAs switch
            {
                Merged => $"{thread} was merged",
                Completed => $"{thread} was completed",
                Unmerged => $"{thread} was closed without merging",
                _ => $"{thread} was closed as {closedAs.Replace('_', ' ')}",
            }, GitHubText.MaxSnippet),
            Channel = repo,
            OccurredAt = at,
            LastActivityAt = at,
            ResolvedInSource = true,
            ResolvedAt = at,
            ResolvedBy = by,
            SettledInSource = Finished(closedAs),
            Hints = new Dictionary<string, string> { [SignalHints.ClosedAs] = closedAs },
        };
    }
}

/// <summary>Who an event is about on GitHub: an id when the payload has one (assignees, reviewers), else a login (mentions).</summary>
public sealed record GitHubTarget(long? Id, string Login)
{
    public static GitHubTarget Of(GitHubUser u) => new(u.Id == 0 ? null : u.Id, u.Login);
}

/// <summary>What one webhook delivery means for Kept.</summary>
public abstract record GitHubEffect;

/// <summary>A signal for whoever <see cref="Target"/> is in Kept (nobody: ignored).</summary>
public sealed record GitHubEmit(GitHubTarget Target, Signal Signal) : GitHubEffect;

/// <summary>That person's signal is done in GitHub (review submitted, unassigned, request removed).</summary>
public sealed record GitHubResolve(GitHubTarget Target, string ExternalId, DateTimeOffset At, SignalActor? By) : GitHubEffect;

/// <summary>
/// The issue or PR closed or merged: every open signal on it, for everyone, is done, and so is every open task tied to
/// it by a link made in Kept (<see cref="GitHubLinkedWork"/>). ClosedAs (<see cref="GitHubSignals.ClosedAs(GitHubIssue)"/>)
/// says whether that closes their tasks or only suggests it.
/// </summary>
public sealed record GitHubResolveThread(string Thread, DateTimeOffset At, SignalActor? By, string ClosedAs = GitHubSignals.Completed, string? Title = null) : GitHubEffect;

/// <summary>The person commented in the thread: their mentions there from before are answered.</summary>
public sealed record GitHubAnswered(GitHubTarget Target, string Thread, DateTimeOffset At) : GitHubEffect;

/// <summary>
/// Maps a webhook delivery (event name and payload) to effects. Pure: no database, no clock, no GitHub. Read-only:
/// nothing here ever writes to GitHub. Unknown events and actions map to nothing.
/// </summary>
public static class GitHubEvents
{
    public static IReadOnlyList<GitHubEffect> Map(string eventName, System.Text.Json.JsonElement payload, DateTimeOffset now)
    {
        var action = GitHubJson.Str(payload, "action");
        var repository = GitHubJson.Obj(payload, "repository");
        var sender = GitHubJson.User(GitHubJson.Obj(payload, "sender"));
        var effects = new List<GitHubEffect>();

        switch (eventName)
        {
            case "issues" or "pull_request":
            {
                var pr = eventName == "pull_request";
                if (GitHubJson.Obj(payload, pr ? "pull_request" : "issue") is not { } obj || GitHubJson.Issue(obj, repository, pr) is not { } item) break;
                var at = item.UpdatedAt == DateTimeOffset.UnixEpoch ? now : item.UpdatedAt;
                switch (action)
                {
                    case "assigned" when GitHubJson.User(GitHubJson.Obj(payload, "assignee")) is { } assignee && !item.Closed:
                        effects.Add(new GitHubEmit(GitHubTarget.Of(assignee), GitHubSignals.Assigned(item, SameAs(sender, assignee) ? null : sender, at)));
                        break;
                    case "unassigned" when GitHubJson.User(GitHubJson.Obj(payload, "assignee")) is { } assignee:
                        effects.Add(new GitHubResolve(GitHubTarget.Of(assignee), GitHubIds.AssignedId(item.Thread), at, Actor(sender)));
                        break;
                    case "review_requested" when pr && GitHubJson.User(GitHubJson.Obj(payload, "requested_reviewer")) is { } reviewer && !item.Closed:
                        effects.Add(new GitHubEmit(GitHubTarget.Of(reviewer), GitHubSignals.ReviewRequested(item, sender, at)));
                        break;
                    case "review_request_removed" when pr && GitHubJson.User(GitHubJson.Obj(payload, "requested_reviewer")) is { } reviewer:
                        effects.Add(new GitHubResolve(GitHubTarget.Of(reviewer), GitHubIds.ReviewId(item.Thread), at, Actor(sender)));
                        break;
                    case "closed":
                        effects.Add(new GitHubResolveThread(item.Thread, item.MergedAt ?? item.ClosedAt ?? at, Actor(sender), GitHubSignals.ClosedAs(item), item.Title));
                        break;
                    case "opened" or "reopened" or "ready_for_review" when !item.Closed:
                        foreach (var a in item.Assignees.Where(a => !SameAs(a, item.Author)))
                        {
                            effects.Add(new GitHubEmit(GitHubTarget.Of(a), GitHubSignals.Assigned(item, item.Author, at)));
                        }

                        foreach (var r in item.RequestedReviewers)
                        {
                            effects.Add(new GitHubEmit(GitHubTarget.Of(r), GitHubSignals.ReviewRequested(item, item.Author, at)));
                        }

                        BodyMentions(effects, item, at);
                        break;
                    case "edited" when !item.Closed:
                        BodyMentions(effects, item, at);
                        break;
                }

                break;
            }

            case "issue_comment" or "pull_request_review_comment" when action == "created":
            {
                var review = eventName == "pull_request_review_comment";
                var parent = GitHubJson.Obj(payload, review ? "pull_request" : "issue");
                if (parent is not { } p || GitHubJson.Issue(p, repository, review ? true : null) is not { } item) break;
                if (GitHubJson.Obj(payload, "comment") is not { } c || GitHubJson.Comment(c) is not { Author: { } author } comment) break;
                var at = comment.CreatedAt == DateTimeOffset.UnixEpoch ? now : comment.CreatedAt;
                effects.Add(new GitHubAnswered(GitHubTarget.Of(author), item.Thread, at));
                if (item.Closed) break;
                var id = review ? GitHubIds.ReviewCommentMention(item.Thread, comment.Id) : GitHubIds.CommentMention(item.Thread, comment.Id);
                foreach (var login in GitHubText.Mentions(comment.Body).Where(l => !l.Equals(author.Login, StringComparison.OrdinalIgnoreCase)))
                {
                    effects.Add(new GitHubEmit(new GitHubTarget(null, login), GitHubSignals.Mention(item, id, author, comment.Body, comment.Url, at)));
                }

                break;
            }

            case "pull_request_review" when action == "submitted":
            {
                if (GitHubJson.Obj(payload, "pull_request") is not { } p || GitHubJson.Issue(p, repository, true) is not { } pr) break;
                if (GitHubJson.Obj(payload, "review") is not { } r || GitHubJson.Comment(r) is not { Author: { } reviewer } review) break;
                var at = review.CreatedAt == DateTimeOffset.UnixEpoch ? now : review.CreatedAt;
                // Reviewed: the request is answered, whatever the verdict.
                effects.Add(new GitHubResolve(GitHubTarget.Of(reviewer), GitHubIds.ReviewId(pr.Thread), at, GitHubSignals.Actor(reviewer)));
                effects.Add(new GitHubAnswered(GitHubTarget.Of(reviewer), pr.Thread, at));
                if (pr.Closed) break;
                foreach (var login in GitHubText.Mentions(review.Body).Where(l => !l.Equals(reviewer.Login, StringComparison.OrdinalIgnoreCase)))
                {
                    effects.Add(new GitHubEmit(new GitHubTarget(null, login), GitHubSignals.Mention(pr, GitHubIds.ReviewMention(pr.Thread, review.Id), reviewer, review.Body, review.Url, at)));
                }

                break;
            }
        }

        return effects;
    }

    private static void BodyMentions(List<GitHubEffect> effects, GitHubIssue item, DateTimeOffset at)
    {
        if (item.Author is not { } author) return;
        foreach (var login in GitHubText.Mentions(item.Body).Where(l => !l.Equals(author.Login, StringComparison.OrdinalIgnoreCase)))
        {
            effects.Add(new GitHubEmit(new GitHubTarget(null, login), GitHubSignals.Mention(item, GitHubIds.BodyMention(item.Thread), author, item.Body, item.Url, item.CreatedAt)));
        }
    }

    private static bool SameAs(GitHubUser? a, GitHubUser? b) => a is not null && b is not null && string.Equals(a.Login, b.Login, StringComparison.OrdinalIgnoreCase);

    private static SignalActor? Actor(GitHubUser? u) => u is null ? null : GitHubSignals.Actor(u);
}
