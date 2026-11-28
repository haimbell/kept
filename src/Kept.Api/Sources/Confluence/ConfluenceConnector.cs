using System.Globalization;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Confluence;

/// <summary>
/// Confluence Cloud, per person and read-only, with that person's own token only. Emits:
/// <list type="bullet">
/// <item>Action items: inline tasks assigned to them and still open, with the task's due date. A task ticked done
/// (or reassigned, or deleted) comes back resolved in the source.</item>
/// <item>Mentions: an @mention in a page or comment, a reply to their comment, a new comment on a page they own.
/// Resolved once they reply in that comment thread (or, for a page mention, comment on or edit the page).</item>
/// </list>
/// Review requests are not emitted: Confluence Cloud has no public API that says who a review is asked of.
/// Incremental by a CQL <c>lastmodified</c> window from the cursor (an ISO instant), with a small overlap; upserts are
/// idempotent, so seeing a change twice is harmless. Every signal links to the page (so a Slack thread that links the
/// same page merges with it) and keeps a short snippet only.
/// </summary>
public sealed class ConfluenceConnector(IConfluenceClient client, KeptDbContext db, ISecretProtector secrets, TimeProvider clock, ILogger<ConfluenceConnector> log)
    : ISignalConnector
{
    /// <summary>At most this many result pages per query and sync (50 hits each); the cursor then resumes where it stopped.</summary>
    public const int MaxSearchPages = 10;

    public const int MaxTaskPages = 10;

    /// <summary>Re-read a little before the cursor: CQL dates have minute precision and indexing lags a bit.</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    public string Provider => SignalProviders.Confluence;

    public async Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var creds = ConfluenceCredentials.FromJson(pull.Session.Credentials);
        if (creds.SiteRef is null)
        {
            throw new ConnectorAuthException("Pick which Confluence site Kept reads.");
        }

        Task Persist(string json, CancellationToken token) => PersistAsync(pull.ConnectionId, json, token);
        var (c, access) = await ConfluenceCredentials.AccessAsync(pull.Session, client, clock, Persist, ct);
        try
        {
            return await PullWithAsync(pull, c, access, ct);
        }
        catch (AtlassianAuthException)
        {
            // The access token was refused before it expired (revoked, rotated elsewhere): refresh once and retry.
            (c, access) = await ConfluenceCredentials.AccessAsync(pull.Session, client, clock, Persist, ct, force: true);
            try
            {
                return await PullWithAsync(pull, c, access, ct);
            }
            catch (AtlassianAuthException e)
            {
                throw new ConnectorAuthException(e.Message);
            }
        }
    }

    private async Task<IReadOnlyList<Signal>> PullWithAsync(SignalPull pull, ConfluenceCredentials creds, string access, CancellationToken ct)
    {
        var site = creds.SiteRef!;
        if (creds.TimeZone is null && await client.TimeZoneAsync(site, access, ct) is { Length: > 0 } zone)
        {
            creds = creds with { TimeZone = zone };
            pull.Session.UpdateCredentials(creds.ToJson());
        }

        var hadCursor = DateTimeOffset.TryParse(pull.Session.Cursor, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var cursor);
        var run = new Run(client, site, access, creds, pull.Now)
        {
            From = hadCursor ? cursor - Overlap : pull.Since,
            Reached = pull.Now,
        };

        // What this connection already emitted: open ones may resolve now, resolved ones must not reopen.
        var known = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.ConnectionId == pull.ConnectionId && s.Provider == SignalProviders.Confluence)
            .OrderByDescending(s => s.OccurredAt).Take(2000)
            .Select(s => new Known(s.ExternalId, s.ThreadId, s.Kind, s.Title, s.ActionTitle, s.Url, s.Snippet, s.ActorName, s.ActorKey, s.Channel, s.OccurredAt, s.DueAt, s.ResolvedInSource))
            .ToListAsync(ct);
        run.Open = known.Where(k => !k.Resolved).ToList();
        run.Resolved = known.Where(k => k.Resolved).Select(k => k.ExternalId).ToHashSet(StringComparer.Ordinal);

        var complete = true;
        try
        {
            await TasksAsync(run, ct);
            await CommentsAsync(run, ct);
            await PageMentionsAsync(run, ct);
        }
        catch (AtlassianRateLimitedException e)
        {
            // Keep what was read; the cursor stays where it was, so the next run reads the rest.
            log.LogInformation("Confluence rate limit for connection {Connection}; resuming next run (retry after {Seconds}s)", pull.ConnectionId, e.RetryAfter.TotalSeconds);
            complete = false;
        }

        if (complete)
        {
            pull.Session.Cursor = run.Reached.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }
        else if (!hadCursor)
        {
            pull.Session.Cursor = null;
        }

        return run.Signals;
    }

    // ---------- (a) Action items ----------

    private async Task TasksAsync(Run run, CancellationToken ct)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        string? next = null;
        for (var page = 0; page < MaxTaskPages; page++)
        {
            var batch = await client.TasksAsync(run.Site, run.Access, run.Me, "incomplete", next, ct);
            foreach (var task in batch.Items)
            {
                open.Add(task.Id);
                if (await run.TaskSignalAsync(task, ct) is { } signal) run.Signals.Add(signal);
            }

            next = batch.Next;
            if (next is null) break;
        }

        // Tracked tasks no longer open for the person: ticked done, reassigned or deleted. Resolved in the source.
        foreach (var known in run.Open.Where(k => k.ExternalId.StartsWith(Ids.Task, StringComparison.Ordinal) && !open.Contains(k.ExternalId[Ids.Task.Length..])).ToList())
        {
            var task = await client.TaskAsync(run.Site, run.Access, known.ExternalId[Ids.Task.Length..], ct);
            if (task is { Complete: false } && task.AssignedTo == run.Me)
            {
                continue; // Still theirs and open (past the page cap): nothing changed.
            }

            var by = task?.CompletedBy is { } who ? await run.ActorAsync(who, ct) : null;
            run.Signals.Add(Resolve(known, task?.CompletedAt ?? run.Now, by) with { DueAt = task?.DueAt ?? known.DueAt });
        }
    }

    // ---------- (b) Comments: mentions, replies to the person, comments on their pages ----------

    private async Task CommentsAsync(Run run, CancellationToken ct)
    {
        var comments = await run.SearchAsync(["comment"], mentionsMe: false, ct);
        var mine = comments.Where(c => c.CreatedBy?.AccountId == run.Me).ToList();
        foreach (var m in mine)
        {
            run.MyReply(Ids.ThreadOf(m), m.CreatedAt);
            if (m.ContainerId is { } page) run.MyPageActivity(page, m.CreatedAt);
        }

        var myIds = mine.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var c in comments.Where(c => c.CreatedBy is { } by && by.AccountId != run.Me))
        {
            var parent = c.Ancestors.Count > 0 ? c.Ancestors[^1] : null;
            var mentioned = ConfluenceText.Mentions(c.Body, run.Me);
            var replyToMe = parent is not null && (myIds.Contains(parent) || await run.CommentAuthorAsync(parent, ct) == run.Me);
            var doc = c.ContainerId is { } id ? await run.DocumentAsync(id, c.ContainerType == "blogpost", ct) : null;
            var onMyPage = parent is null && doc?.OwnerId == run.Me;
            if (!(mentioned || replyToMe || onMyPage) || doc is null)
            {
                continue;
            }

            var externalId = Ids.Comment + c.Id;
            var thread = Ids.ThreadOf(c);
            var replied = run.RepliedAt(thread) is { } at && at > c.CreatedAt ? at : (DateTimeOffset?)null;
            if (replied is null ? run.Resolved.Contains(externalId) : !run.IsOpen(externalId))
            {
                // Already answered: an edit must not reopen it, and one Kept never saw open is not news.
                continue;
            }

            var actor = Actor(c.CreatedBy!);
            var text = ConfluenceText.ToText(c.Body, run.NameOf);
            var verb = mentioned ? "mentioned you" : replyToMe ? "replied to your comment" : "commented on your page";
            run.Signals.Add(new Signal
            {
                Provider = SignalProviders.Confluence,
                Kind = SignalKind.Mention,
                ExternalId = externalId,
                ThreadId = Ids.Thread + thread,
                Url = run.PageUrl(doc.Id, doc.WebUi),
                RelatedUrls = c.WebUi is { } web ? [run.SiteUrl(web)] : [],
                Title = Title(doc.Title),
                ActionTitle = ConfluenceText.Clip($"Reply to {actor.Display} · {Title(doc.Title)}", 300),
                Snippet = ConfluenceText.Snippet(text, "@" + run.Creds.Name) is { } s ? $"{actor.Display} {verb}: {s}" : null,
                Actor = actor,
                Channel = Channel(c.SpaceKey ?? doc.SpaceKey),
                OccurredAt = c.CreatedAt,
                LastActivityAt = c.ModifiedAt,
                ResolvedInSource = replied is not null,
                ResolvedAt = replied,
                ResolvedBy = replied is not null ? run.Self : null,
            });
            run.Emitted.Add(externalId);
        }

        // Comments from earlier syncs that the person has now answered in the same thread.
        foreach (var known in run.Open.Where(k => k.ExternalId.StartsWith(Ids.Comment, StringComparison.Ordinal) && !run.Emitted.Contains(k.ExternalId)))
        {
            var thread = known.ThreadId is { } t && t.StartsWith(Ids.Thread, StringComparison.Ordinal) ? t[Ids.Thread.Length..] : null;
            if (thread is not null && run.RepliedAt(thread) is { } at && at > known.OccurredAt)
            {
                run.Signals.Add(Resolve(known, at, run.Self));
            }
        }
    }

    // ---------- (b) Mentions in pages and blog posts ----------

    private async Task PageMentionsAsync(Run run, CancellationToken ct)
    {
        var pages = await run.SearchAsync(["page", "blogpost"], mentionsMe: true, ct);
        foreach (var p in pages)
        {
            // The person editing the page themselves counts as having seen it.
            if (p.ModifiedBy?.AccountId == run.Me) run.MyPageActivity(p.Id, p.ModifiedAt);
        }

        foreach (var p in pages.Where(p => p.ModifiedBy?.AccountId != run.Me))
        {
            var externalId = Ids.PageMention + p.Id;
            // CQL already matched the mention; the body check only guards a stale index.
            if (run.Emitted.Contains(externalId) || (p.Body is not null && !ConfluenceText.Mentions(p.Body, run.Me))) continue;
            var seen = run.PageActivity(p.Id) is { } at && at > p.ModifiedAt ? at : (DateTimeOffset?)null;
            if (seen is null ? run.Resolved.Contains(externalId) : !run.IsOpen(externalId)) continue;

            var editor = p.ModifiedBy ?? p.CreatedBy;
            var actor = editor is null ? null : Actor(editor);
            var text = ConfluenceText.ToText(p.Body, run.NameOf);
            run.Signals.Add(new Signal
            {
                Provider = SignalProviders.Confluence,
                Kind = SignalKind.Mention,
                ExternalId = externalId,
                ThreadId = Ids.Page + p.Id,
                Url = run.PageUrl(p.Id, p.WebUi),
                Title = Title(p.Title),
                ActionTitle = ConfluenceText.Clip($"Mentioned by {actor?.Display ?? "a teammate"} · {Title(p.Title)}", 300),
                Snippet = ConfluenceText.Snippet(text, "@" + run.Creds.Name),
                Actor = actor,
                Channel = Channel(p.SpaceKey),
                OccurredAt = p.ModifiedAt,
                LastActivityAt = p.ModifiedAt,
                ResolvedInSource = seen is not null,
                ResolvedAt = seen,
                ResolvedBy = seen is not null ? run.Self : null,
            });
            run.Emitted.Add(externalId);
        }

        // Earlier page mentions the person has since answered (a comment on the page) or edited.
        foreach (var known in run.Open.Where(k => k.ExternalId.StartsWith(Ids.PageMention, StringComparison.Ordinal) && !run.Emitted.Contains(k.ExternalId)))
        {
            if (run.PageActivity(known.ExternalId[Ids.PageMention.Length..]) is { } at && at > known.OccurredAt)
            {
                run.Signals.Add(Resolve(known, at, run.Self));
            }
        }
    }

    // ---------- Helpers ----------

    private async Task PersistAsync(Guid connectionId, string json, CancellationToken ct)
    {
        // The sync's own context (same scope): the connection row is already tracked.
        var connection = await db.Connections.FindAsync([connectionId], ct);
        if (connection is null) return;
        connection.CredentialsCiphertext = secrets.Protect(json);
        await db.SaveChangesAsync(ct);
    }

    private static Signal Resolve(Known k, DateTimeOffset at, SignalActor? by) => new()
    {
        Provider = SignalProviders.Confluence,
        Kind = k.Kind,
        ExternalId = k.ExternalId,
        ThreadId = k.ThreadId,
        Url = k.Url,
        Title = k.Title,
        ActionTitle = k.ActionTitle,
        Snippet = k.Snippet,
        Actor = k.ActorName is null && k.ActorKey is null ? null : new SignalActor(k.ActorName, k.ActorKey?.Contains('@') == true ? k.ActorKey : null, k.ActorKey?.Contains('@') == true ? null : k.ActorKey),
        Channel = k.Channel,
        OccurredAt = k.OccurredAt,
        DueAt = k.DueAt,
        ResolvedInSource = true,
        ResolvedAt = at,
        ResolvedBy = by,
    };

    internal static SignalActor Actor(ConfluenceUser u) => new(u.Name ?? "Someone", u.Email, u.AccountId, u.App);

    private static string Title(string title) => string.IsNullOrWhiteSpace(title) ? "Untitled page" : title;

    private static string? Channel(string? spaceKey) => spaceKey is { Length: > 0 } k ? $"{k} space" : null;

    private sealed record Known(
        string ExternalId, string? ThreadId, SignalKind Kind, string Title, string? ActionTitle, string? Url, string? Snippet,
        string? ActorName, string? ActorKey, string? Channel, DateTimeOffset OccurredAt, DateTimeOffset? DueAt, bool Resolved);

    /// <summary>External and thread id prefixes. Stable: changing one would duplicate every stored signal.</summary>
    internal static class Ids
    {
        public const string Task = "task:";
        public const string Comment = "comment:";
        public const string PageMention = "page-mention:";
        public const string Page = "page:";
        public const string Thread = "comment-thread:";

        /// <summary>A comment's thread: its root comment (the first ancestor), else itself.</summary>
        public static string ThreadOf(ConfluenceContent c) => c.Ancestors.Count > 0 ? c.Ancestors[0] : c.Id;
    }

    /// <summary>One pull's state: the person, the window, lookups cached for the run, and what was emitted.</summary>
    private sealed class Run(IConfluenceClient client, ConfluenceSiteRef site, string access, ConfluenceCredentials creds, DateTimeOffset now)
    {
        private readonly Dictionary<string, ConfluenceDocument?> _docs = [];
        private readonly Dictionary<string, ConfluenceUser?> _users = [];
        private readonly Dictionary<string, string?> _authors = [];
        private readonly Dictionary<string, DateTimeOffset> _replies = [];
        private readonly Dictionary<string, DateTimeOffset> _pageActivity = [];

        public ConfluenceSiteRef Site => site;
        public string Access => access;
        public ConfluenceCredentials Creds => creds;
        public string Me => creds.AccountId;
        public DateTimeOffset Now => now;
        public SignalActor Self => new(creds.Name, creds.Email, creds.AccountId);
        public required DateTimeOffset From { get; init; }

        /// <summary>Where the next pull starts: now, or the last change read when a query hit the page cap.</summary>
        public DateTimeOffset Reached { get; set; }

        public List<Known> Open { get; set; } = [];

        public bool IsOpen(string externalId) => Open.Any(k => k.ExternalId == externalId);
        public HashSet<string> Resolved { get; set; } = [];
        public List<Signal> Signals { get; } = [];
        public HashSet<string> Emitted { get; } = new(StringComparer.Ordinal);

        public string? NameOf(string accountId) =>
            accountId == creds.AccountId ? creds.Name : _users.GetValueOrDefault(accountId)?.Name;

        public void MyReply(string thread, DateTimeOffset at)
        {
            if (!_replies.TryGetValue(thread, out var seen) || at > seen) _replies[thread] = at;
        }

        public DateTimeOffset? RepliedAt(string thread) => _replies.TryGetValue(thread, out var at) ? at : null;

        public void MyPageActivity(string page, DateTimeOffset at)
        {
            if (!_pageActivity.TryGetValue(page, out var seen) || at > seen) _pageActivity[page] = at;
        }

        public DateTimeOffset? PageActivity(string page) => _pageActivity.TryGetValue(page, out var at) ? at : null;

        public string SiteUrl(string webUi) => webUi.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? webUi : $"{site.Url}/wiki{webUi}";

        public string PageUrl(string id, string? webUi) =>
            webUi is { Length: > 0 } w ? SiteUrl(StripCommentFocus(w)) : $"{site.Url}/wiki/pages/viewpage.action?pageId={Uri.EscapeDataString(id)}";

        private static string StripCommentFocus(string webUi)
        {
            var q = webUi.IndexOfAny(['?', '#']);
            return q < 0 ? webUi : webUi[..q];
        }

        public async Task<List<ConfluenceContent>> SearchAsync(IReadOnlyList<string> types, bool mentionsMe, CancellationToken ct)
        {
            var query = new ConfluenceQuery(types, From, now, mentionsMe, creds.TimeZone);
            var all = new List<ConfluenceContent>();
            var start = 0;
            for (var page = 0; page < MaxSearchPages; page++)
            {
                var batch = await client.SearchAsync(site, access, query, start, ct);
                all.AddRange(batch.Items);
                if (batch.Next is null || !int.TryParse(batch.Next, CultureInfo.InvariantCulture, out start))
                {
                    return Window(all);
                }
            }

            // Capped: resume from the last change read (ordered oldest first), not from now.
            if (all.Count > 0 && all.Max(c => c.ModifiedAt) is var last && last < Reached) Reached = last;
            return Window(all);
        }

        private List<ConfluenceContent> Window(List<ConfluenceContent> all) =>
            [.. all.Where(c => c.ModifiedAt >= From).GroupBy(c => c.Id).Select(g => g.OrderByDescending(c => c.ModifiedAt).First()).OrderBy(c => c.ModifiedAt)];

        public async Task<ConfluenceDocument?> DocumentAsync(string id, bool blogPost, CancellationToken ct)
        {
            if (!_docs.TryGetValue(id, out var doc))
            {
                doc = await client.DocumentAsync(site, access, id, blogPost, ct);
                _docs[id] = doc;
            }

            return doc;
        }

        public async Task<string?> CommentAuthorAsync(string id, CancellationToken ct)
        {
            if (!_authors.TryGetValue(id, out var author))
            {
                author = await client.CommentAuthorAsync(site, access, id, ct);
                _authors[id] = author;
            }

            return author;
        }

        public async Task<SignalActor?> ActorAsync(string accountId, CancellationToken ct)
        {
            if (accountId == creds.AccountId) return Self;
            if (!_users.TryGetValue(accountId, out var user))
            {
                user = await client.UserAsync(site, access, accountId, ct);
                _users[accountId] = user;
            }

            return user is null ? new SignalActor("Someone", null, accountId) : Actor(user);
        }

        public async Task<Signal?> TaskSignalAsync(ConfluenceTask task, CancellationToken ct)
        {
            var blog = task.PageId is null && task.BlogPostId is not null;
            var docId = task.PageId ?? task.BlogPostId;
            var doc = docId is null ? null : await DocumentAsync(docId, blog, ct);
            if (doc is null) return null;

            // A task the person wrote for themselves has no other sender (and isn't "their own message" noise).
            var actor = task.CreatedBy is { } by && by != Me ? await ActorAsync(by, ct) : null;
            var text = ConfluenceText.ToText(task.Body, NameOf);
            return new Signal
            {
                Provider = SignalProviders.Confluence,
                Kind = SignalKind.ActionItem,
                ExternalId = Ids.Task + task.Id,
                ThreadId = Ids.Page + doc.Id,
                Url = PageUrl(doc.Id, doc.WebUi),
                Title = Title(doc.Title),
                ActionTitle = text.Length > 0 ? ConfluenceText.Clip(text, 120) : null,
                Snippet = ConfluenceText.Snippet(text),
                Actor = actor,
                Channel = Channel(doc.SpaceKey),
                OccurredAt = task.CreatedAt,
                LastActivityAt = task.UpdatedAt,
                DueAt = task.DueAt,
                ResolvedInSource = task.Complete,
                ResolvedAt = task.Complete ? task.CompletedAt ?? now : null,
            };
        }
    }
}
