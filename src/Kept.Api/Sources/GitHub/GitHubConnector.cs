using System.Globalization;
using System.Net;
using Kept.Api.Intake;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// GitHub per person, read-only, with that person's own user token (so only repositories the App is installed on and
/// the person can see). The polling path: it works without a public URL, and with webhooks it catches anything a
/// delivery missed. Emits the same signals as the webhooks:
/// <list type="bullet">
/// <item>Open issues and pull requests assigned to the person. Closed, merged or reassigned: resolved in the source.</item>
/// <item>Open pull requests that ask the person's own review. Merged, closed, reviewed or no longer asked: resolved.</item>
/// <item>@mentions in descriptions and comments of issues and PRs changed since the cursor. Answered by the person's
/// own comment in the thread, or the thread closed: resolved.</item>
/// <item>The person's open tasks tied to an issue or PR by a link made in Kept (an agent, add_task, an agent's PR) with
/// no signal of their own on it: closed or merged, the same as a signal of theirs (<see cref="GitHubLinkedWork"/>).</item>
/// </list>
/// An issue or PR that left as finished work (merged, or completed) closes the person's task on it; one closed as not
/// planned, a duplicate or unmerged only suggests done (#192). Suggestions from before that get the same rule once.
/// The cursor is an ISO instant with a small overlap; upserts are idempotent, so seeing a change twice is harmless.
/// </summary>
public sealed class GitHubConnector(IGitHubClient github, KeptDbContext db, GitHubLinkedWork linked, ISecretProtector secrets, IOptions<GitHubOptions> options,
    TimeProvider clock, ILogger<GitHubConnector> log) : ISignalConnector
{
    /// <summary>Re-read a little before the cursor: search indexing lags a bit.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    /// <summary>Tracked items that left a search are checked one by one, at most this many per sync.</summary>
    public const int MaxChecks = 30;

    /// <summary>Issues and PRs tied to open tasks only by a link, checked one by one: at most this many per sync, in turns.</summary>
    public const int MaxLinkedChecks = 10;

    public string Provider => SignalProviders.GitHub;

    public async Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var o = options.Value;
        var app = o.Enabled ? new GitHubAppCredentials(o.ClientId!, o.ClientSecret!) : null;
        Task Persist(string json, CancellationToken token) => PersistAsync(pull.ConnectionId, json, token);
        var creds = await GitHubCredentials.AccessAsync(pull.Session, github, app, clock, Persist, ct);
        try
        {
            return await PullWithAsync(pull, creds, ct);
        }
        catch (GitHubAuthException)
        {
            // Refused before it expired (rotated elsewhere): refresh once and retry.
            if (creds.RefreshToken is null) throw new ConnectorAuthException("GitHub refused the token. Connect GitHub again.");
            creds = await GitHubCredentials.AccessAsync(pull.Session, github, app, clock, Persist, ct, force: true);
            try
            {
                return await PullWithAsync(pull, creds, ct);
            }
            catch (GitHubAuthException e)
            {
                throw new ConnectorAuthException(e.Message);
            }
        }
    }

    private async Task<IReadOnlyList<Signal>> PullWithAsync(SignalPull pull, GitHubCredentials creds, CancellationToken ct)
    {
        var hadCursor = DateTimeOffset.TryParse(pull.Session.Cursor, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var cursor);
        var run = new Run(github, creds, pull.Now, Math.Clamp(options.Value.MaxSearchPages, 1, 20), log) { From = hadCursor ? cursor - Overlap : pull.Since };

        // What this connection (or a webhook for this person) already reported: open ones may resolve now.
        var known = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.Provider == SignalProviders.GitHub && s.UserId == pull.UserId && !s.ResolvedInSource)
            .OrderByDescending(s => s.OccurredAt).Take(1000)
            .ToListAsync(ct);

        var complete = true;
        try
        {
            await AssignedAsync(run, known, ct);
            await ReviewsAsync(run, known, ct);
            await MentionsAsync(run, known, ct);
            if (pull.UserId is { } user)
            {
                await LinkedAsync(run, user, known, ct);
                await SettleSuggestedAsync(run, user, ct);
            }
        }
        catch (GitHubRateLimitedException e)
        {
            // Keep what was read; the cursor stays, so the next run reads the rest.
            log.LogInformation("GitHub rate limit for connection {Connection}; resuming next run (retry after {Seconds}s)", pull.ConnectionId, e.RetryAfter.TotalSeconds);
            complete = false;
        }

        if (complete && !run.Refused)
        {
            pull.Session.Cursor = pull.Now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }
        else if (!hadCursor)
        {
            pull.Session.Cursor = null;
        }

        return run.Signals;
    }

    // ---------- Assigned issues and pull requests ----------

    private async Task AssignedAsync(Run run, List<IncomingSignal> known, CancellationToken ct)
    {
        var (open, capped) = await run.SearchIssuesAndPullsAsync("is:open archived:false assignee:@me", ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tracked = known.Select(k => k.ExternalId).ToHashSet(StringComparer.Ordinal);
        foreach (var i in open)
        {
            seen.Add(i.Thread);
            // Already tracked and open: nothing new (and a webhook's "Dana assigned you" stays as it was).
            if (!tracked.Contains(GitHubIds.AssignedId(i.Thread))) run.Signals.Add(GitHubSignals.Assigned(i, null, i.UpdatedAt));
        }

        if (capped) return; // Some open ones weren't listed: nothing can be called gone.
        foreach (var k in known.Where(k => k.ExternalId.StartsWith(GitHubIds.Assigned, StringComparison.Ordinal) && k.ThreadId is { } t && !seen.Contains(t)).Take(MaxChecks))
        {
            var issue = await run.IssueAsync(k.ThreadId!, ct);
            if (issue is { Closed: false } && issue.Assignees.Any(a => a.Id == run.Creds.UserId)) continue;
            // Closed, merged, reassigned or gone.
            var at = issue?.MergedAt ?? issue?.ClosedAt ?? run.Now;
            run.Signals.Add(GitHubSignals.Resolved(IntakeService.ToSignal(k), at, issue?.ClosedBy is { } by ? GitHubSignals.Actor(by) : null, issue is { Closed: true } ? GitHubSignals.ClosedAs(issue) : null));
        }
    }

    // ---------- Review requests ----------

    private async Task ReviewsAsync(Run run, List<IncomingSignal> known, CancellationToken ct)
    {
        // user-review-requested: asked of the person, not of a team they're in.
        var (open, capped) = await run.SearchAsync("is:pr is:open archived:false user-review-requested:@me", ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tracked = known.Select(k => k.ExternalId).ToHashSet(StringComparer.Ordinal);
        foreach (var pr in open)
        {
            seen.Add(pr.Thread);
            if (!tracked.Contains(GitHubIds.ReviewId(pr.Thread))) run.Signals.Add(GitHubSignals.ReviewRequested(pr, pr.Author, pr.UpdatedAt));
        }

        if (capped) return;
        foreach (var k in known.Where(k => k.ExternalId.StartsWith(GitHubIds.Review, StringComparison.Ordinal) && k.ThreadId is { } t && !seen.Contains(t)).Take(MaxChecks))
        {
            var pr = await run.IssueAsync(k.ThreadId!, ct);
            if (pr is { Closed: false } && pr.RequestedReviewers.Any(r => r.Id == run.Creds.UserId)) continue;
            // Merged, closed, or no longer asked: the person reviewed it (or was taken off it).
            var at = pr?.MergedAt ?? pr?.ClosedAt ?? run.Now;
            run.Signals.Add(GitHubSignals.Resolved(IntakeService.ToSignal(k), at, pr is { Closed: false } ? run.Self : null, pr is { Closed: true } ? GitHubSignals.ClosedAs(pr) : null));
        }
    }

    // ---------- Mentions ----------

    private async Task MentionsAsync(Run run, List<IncomingSignal> known, CancellationToken ct)
    {
        var since = run.From.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var (items, _) = await run.SearchIssuesAndPullsAsync($"mentions:@me updated:>={since}", ct);
        var me = run.Creds.Login;
        foreach (var i in items)
        {
            var open = known.Where(k => k.ThreadId == i.Thread && GitHubIds.IsMentionIn(k.ExternalId, i.Thread)).ToList();
            if (i.Closed)
            {
                foreach (var k in open) run.Signals.Add(GitHubSignals.Resolved(IntakeService.ToSignal(k), i.MergedAt ?? i.ClosedAt ?? run.Now, null, GitHubSignals.ClosedAs(i)));
                continue;
            }

            var found = new List<Signal>();
            if (i.Author is { } author && !author.Login.Equals(me, StringComparison.OrdinalIgnoreCase) && i.CreatedAt >= run.From && GitHubText.MentionsLogin(i.Body, me))
            {
                found.Add(GitHubSignals.Mention(i, GitHubIds.BodyMention(i.Thread), author, i.Body, i.Url, i.CreatedAt));
            }

            DateTimeOffset? replied = null;
            foreach (var c in await github.CommentsAsync(run.Creds.AccessToken, i.Repo, i.Number, run.From, ct))
            {
                if (c.Author is not { } by) continue;
                if (by.Login.Equals(me, StringComparison.OrdinalIgnoreCase))
                {
                    replied = replied is { } r && r > c.CreatedAt ? r : c.CreatedAt;
                }
                else if (GitHubText.MentionsLogin(c.Body, me))
                {
                    found.Add(GitHubSignals.Mention(i, GitHubIds.CommentMention(i.Thread, c.Id), by, c.Body, c.Url, c.CreatedAt));
                }
            }

            foreach (var s in found)
            {
                run.Signals.Add(replied is { } at && at > s.OccurredAt ? GitHubSignals.Resolved(s, at, run.Self) : s);
            }

            // Mentions from earlier syncs (or webhooks) the person has now answered in the same thread.
            var emitted = found.Select(s => s.ExternalId).ToHashSet(StringComparer.Ordinal);
            foreach (var k in open.Where(k => !emitted.Contains(k.ExternalId)))
            {
                if (replied is { } at && at > k.OccurredAt) run.Signals.Add(GitHubSignals.Resolved(IntakeService.ToSignal(k), at, run.Self));
            }
        }
    }

    // ---------- Tasks tied to an issue or PR by a link ----------

    private async Task LinkedAsync(Run run, Guid userId, List<IncomingSignal> known, CancellationToken ct)
    {
        // A thread with an open signal is the steps above's; one a signal already spoke for is settled.
        var tracked = known.Select(k => k.ThreadId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        // A task Kept only suggests done for is still checked: its other issue or PR may finish it (#192).
        var work = await linked.WithoutOwnSignalAsync([.. (await linked.ForOwnerAsync(userId, ct)).Where(w => !tracked.Contains(w.Thread))], ct, finished: true);
        var threads = work.Select(w => w.Thread).Distinct().Order(StringComparer.Ordinal).ToList();
        foreach (var thread in InTurn(threads, run.Now, MaxLinkedChecks))
        {
            var issue = await run.IssueAsync(thread, ct);
            // Still open, or gone (deleted, no access): nothing to say.
            if (issue is not { Closed: true }) continue;
            run.Signals.AddRange(await linked.DoneAsync([.. work.Where(w => w.Thread == thread)], issue.MergedAt ?? issue.ClosedAt ?? run.Now,
                issue.ClosedBy is { } by ? GitHubSignals.Actor(by) : null, GitHubSignals.ClosedAs(issue), issue.Title, ct));
        }
    }

    // ---------- Done in GitHub, only suggested before #192 ----------

    /// <summary>
    /// Tasks still waiting on the person's Mark done for GitHub work that closed before Kept closed finished work itself
    /// (#192) get the same rule once: merged or completed, the signal comes again settled, and the sink closes the task.
    /// One kept only as "closed" (completed or not planned wasn't kept then) is asked of GitHub, a few per sync in turns;
    /// not planned, a duplicate or unmerged, its suggestion stays and now says so, so it isn't asked again.
    /// </summary>
    private async Task SettleSuggestedAsync(Run run, Guid userId, CancellationToken ct)
    {
        var rows = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.Provider == SignalProviders.GitHub && s.UserId == userId && s.SuggestDone && s.ResolvedInSource && s.ThreadId != null && s.HintsJson != null)
            .Where(s => db.WorkItems.Any(w => w.Id == s.WorkItemId && w.OwnerId == userId && w.Status == WorkStatus.Open))
            .OrderBy(s => s.ResolvedAt).Take(200).ToListAsync(ct);
        var unknown = new List<IncomingSignal>();
        foreach (var row in rows)
        {
            var how = ClosedAsOf(row.HintsJson);
            if (GitHubSignals.Finished(how)) run.Signals.Add(GitHubSignals.Resolved(IntakeService.ToSignal(row), row.ResolvedAt ?? run.Now, null, how));
            else if (how == GitHubSignals.Closed) unknown.Add(row);
        }

        var threads = unknown.Select(r => r.ThreadId!).Distinct().Order(StringComparer.Ordinal).ToList();
        foreach (var thread in InTurn(threads, run.Now, MaxLinkedChecks))
        {
            // Reopened, or gone (deleted, no access): it stays as it is.
            if (await run.IssueAsync(thread, ct) is not { Closed: true } issue) continue;
            foreach (var row in unknown.Where(r => r.ThreadId == thread))
            {
                run.Signals.Add(GitHubSignals.Resolved(IntakeService.ToSignal(row), row.ResolvedAt ?? run.Now, null, GitHubSignals.ClosedAs(issue)));
            }
        }
    }

    /// <summary>The <see cref="SignalHints.ClosedAs"/> a stored signal carries, if any.</summary>
    public static string? ClosedAsOf(string? hintsJson)
    {
        try
        {
            return hintsJson is not null && System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(hintsJson) is { } hints
                && hints.TryGetValue(SignalHints.ClosedAs, out var how) ? how : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>At most <paramref name="max"/> of them, a different stretch each five minutes, so a long list is checked in turns.</summary>
    public static IEnumerable<string> InTurn(List<string> all, DateTimeOffset now, int max)
    {
        if (all.Count <= max) return all;
        var from = (int)(now.ToUnixTimeSeconds() / 300 * max % all.Count);
        return Enumerable.Range(0, max).Select(i => all[(from + i) % all.Count]);
    }

    private async Task PersistAsync(Guid connectionId, string json, CancellationToken ct)
    {
        var connection = await db.Connections.FindAsync([connectionId], ct);
        if (connection is null) return;
        connection.CredentialsCiphertext = secrets.Protect(json);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>One pull's state: the person, the window, and what was emitted.</summary>
    private sealed class Run(IGitHubClient github, GitHubCredentials creds, DateTimeOffset now, int maxPages, ILogger log)
    {
        public GitHubCredentials Creds => creds;
        public DateTimeOffset Now => now;
        public SignalActor Self => GitHubSignals.Actor(new GitHubUser(creds.UserId, creds.Login, creds.Name));
        public required DateTimeOffset From { get; init; }
        public List<Signal> Signals { get; } = [];

        /// <summary>A search GitHub refused (422): the cursor stays, so the window is read again next run.</summary>
        public bool Refused { get; private set; }

        /// <summary>
        /// A GitHub App's user token can't search issues and pull requests together: a query without is:issue or
        /// is:pull-request gets a 422. So one search each, merged.
        /// </summary>
        public async Task<(List<GitHubIssue> Items, bool Capped)> SearchIssuesAndPullsAsync(string query, CancellationToken ct)
        {
            var (issues, issuesCapped) = await SearchAsync($"is:issue {query}", ct);
            var (pulls, pullsCapped) = await SearchAsync($"is:pr {query}", ct);
            return (Distinct([.. issues, .. pulls]), issuesCapped || pullsCapped);
        }

        /// <returns>The results, and whether they may be incomplete: the page cap cut them short, or GitHub refused
        /// the query (422). Either way nothing missing from them may be called gone.</returns>
        public async Task<(List<GitHubIssue> Items, bool Capped)> SearchAsync(string query, CancellationToken ct)
        {
            var all = new List<GitHubIssue>();
            for (var page = 1; page <= maxPages; page++)
            {
                GitHubSearchPage batch;
                try
                {
                    batch = await github.SearchAsync(creds.AccessToken, query, page, ct);
                }
                catch (GitHubApiException e) when (e.Status == HttpStatusCode.UnprocessableEntity)
                {
                    // Nothing this token can search (yet), or a query GitHub won't take: skip it, keep the rest of the sync.
                    log.LogWarning("GitHub refused the search {Query} for {Login}: {Reason}", query, creds.Login, e.Message);
                    Refused = true;
                    return (Distinct(all), true);
                }

                all.AddRange(batch.Items);
                if (!batch.HasMore) return (Distinct(all), false);
            }

            return (Distinct(all), true);
        }

        private static List<GitHubIssue> Distinct(List<GitHubIssue> all) => [.. all.GroupBy(i => i.Thread).Select(g => g.First())];

        public Task<GitHubIssue?> IssueAsync(string thread, CancellationToken ct)
        {
            var hash = thread.LastIndexOf('#');
            return hash > 0 && int.TryParse(thread[(hash + 1)..], CultureInfo.InvariantCulture, out var number)
                ? github.IssueAsync(creds.AccessToken, thread[..hash], number, ct)
                : Task.FromResult<GitHubIssue?>(null);
        }
    }
}
