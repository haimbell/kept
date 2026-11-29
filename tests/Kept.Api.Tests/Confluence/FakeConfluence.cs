using System.Collections.Concurrent;
using Kept.Api.Sources.Confluence;

namespace Kept.Api.Tests.Confluence;

/// <summary>
/// Atlassian in memory: one Confluence site, accounts by id, rotating refresh tokens ("rt-{account}-{n}", each usable
/// once) and access tokens "at-{account}-{n}". It records every token used and every search, so tests can prove whose
/// token Kept used and what it asked for. Search honours the type, the lastmodified window and mention = currentUser().
/// </summary>
internal sealed class FakeConfluence : IConfluenceClient
{
    public const string CloudId = "cloud-acme";
    public const string SiteUrl = "https://acme.atlassian.net";

    public static readonly ConfluenceSiteRef Site = new(CloudId, SiteUrl);

    private int _issued;

    public List<AtlassianSite> Sites { get; } = [new(CloudId, SiteUrl, "Acme", [.. AtlassianScopes.All.Where(s => s.EndsWith(":confluence", StringComparison.Ordinal))])];
    public ConcurrentDictionary<string, AtlassianAccount> Accounts { get; } = new();
    public ConcurrentDictionary<string, ConfluenceUser> Users { get; } = new();
    public ConcurrentDictionary<string, ConfluenceDocument> Documents { get; } = new();
    public List<ConfluenceTask> Tasks { get; } = [];
    public List<ConfluenceContent> Content { get; } = [];

    /// <summary>The scopes the consent screen grants (tests untick some).</summary>
    public string GrantedScope { get; set; } = string.Join(' ', AtlassianScopes.All);

    /// <summary>Access tokens Atlassian refuses (revoked or expired early).</summary>
    public HashSet<string> RefusedAccessTokens { get; } = [];

    /// <summary>Refresh tokens already used (rotation) or revoked: using one again fails.</summary>
    public HashSet<string> SpentRefreshTokens { get; } = [];

    /// <summary>Searches that answer 429 for longer than a sync waits, before the rest succeed.</summary>
    public int RateLimitedSearches { get; set; }

    /// <summary>When set, every search fails with it (a sync that breaks after the token was refreshed).</summary>
    public Exception? FailSearchWith { get; set; }

    public ConcurrentQueue<string> TokensUsed { get; } = new();
    public ConcurrentQueue<string> RefreshesUsed { get; } = new();
    public ConcurrentQueue<ConfluenceQuery> Queries { get; } = new();

    public static string StateOf(string url)
    {
        var query = new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        return query["state"];
    }

    public AtlassianAccount AddAccount(string accountId, string name, string? email = null)
    {
        var account = new AtlassianAccount(accountId, email, name);
        Accounts[accountId] = account;
        Users[accountId] = new ConfluenceUser(accountId, name, email);
        return account;
    }

    public string AuthorizeUrl(string state, IReadOnlyCollection<string> scopes, string redirectUri) =>
        $"https://auth.atlassian.example/authorize?state={Uri.EscapeDataString(state)}&scope={Uri.EscapeDataString(string.Join(' ', scopes))}&redirect_uri={Uri.EscapeDataString(redirectUri)}";

    public Task<AtlassianToken> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        var account = code["code:".Length..];
        return Task.FromResult(new AtlassianToken($"at-{account}-0", $"rt-{account}-0", 3600, GrantedScope));
    }

    public Task<AtlassianToken> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        RefreshesUsed.Enqueue(refreshToken);
        lock (SpentRefreshTokens)
        {
            if (!SpentRefreshTokens.Add(refreshToken))
            {
                throw new AtlassianAuthException("invalid_grant");
            }
        }

        var account = AccountOf(refreshToken);
        var n = Interlocked.Increment(ref _issued);
        return Task.FromResult(new AtlassianToken($"at-{account}-{n}", $"rt-{account}-{n}", 3600, GrantedScope));
    }

    public Task<AtlassianAccount> MeAsync(string accessToken, CancellationToken ct) => Task.FromResult(Accounts[Use(accessToken)]);

    public Task<IReadOnlyList<AtlassianSite>> AccessibleResourcesAsync(string accessToken, CancellationToken ct)
    {
        Use(accessToken);
        return Task.FromResult<IReadOnlyList<AtlassianSite>>([.. Sites]);
    }

    public Task<string?> TimeZoneAsync(ConfluenceSiteRef site, string accessToken, CancellationToken ct)
    {
        Use(accessToken);
        return Task.FromResult<string?>("Europe/Malta");
    }

    public Task<ConfluencePage<ConfluenceTask>> TasksAsync(ConfluenceSiteRef site, string accessToken, string assigneeId, string status, string? cursor, CancellationToken ct)
    {
        Use(accessToken);
        lock (Tasks)
        {
            return Task.FromResult(new ConfluencePage<ConfluenceTask>([.. Tasks.Where(t => t.AssignedTo == assigneeId && t.Status == status)], null));
        }
    }

    public Task<ConfluenceTask?> TaskAsync(ConfluenceSiteRef site, string accessToken, string taskId, CancellationToken ct)
    {
        Use(accessToken);
        lock (Tasks)
        {
            return Task.FromResult(Tasks.FirstOrDefault(t => t.Id == taskId));
        }
    }

    public Task<ConfluenceDocument?> DocumentAsync(ConfluenceSiteRef site, string accessToken, string id, bool blogPost, CancellationToken ct)
    {
        Use(accessToken);
        return Task.FromResult(Documents.GetValueOrDefault(id));
    }

    public Task<ConfluenceUser?> UserAsync(ConfluenceSiteRef site, string accessToken, string accountId, CancellationToken ct)
    {
        Use(accessToken);
        return Task.FromResult(Users.GetValueOrDefault(accountId));
    }

    public Task<string?> CommentAuthorAsync(ConfluenceSiteRef site, string accessToken, string commentId, CancellationToken ct)
    {
        Use(accessToken);
        lock (Content)
        {
            return Task.FromResult(Content.FirstOrDefault(c => c.Id == commentId)?.CreatedBy?.AccountId);
        }
    }

    public Task<ConfluencePage<ConfluenceContent>> SearchAsync(ConfluenceSiteRef site, string accessToken, ConfluenceQuery query, int start, CancellationToken ct)
    {
        var me = Use(accessToken);
        Queries.Enqueue(query);
        if (FailSearchWith is { } failure) throw failure;
        if (RateLimitedSearches > 0)
        {
            RateLimitedSearches--;
            throw new AtlassianRateLimitedException(TimeSpan.FromMinutes(2));
        }

        lock (Content)
        {
            var hits = Content
                .Where(c => query.Types.Contains(c.Type) && c.ModifiedAt >= query.From)
                .Where(c => !query.MentionsMe || ConfluenceText.Mentions(c.Body, me))
                .OrderBy(c => c.ModifiedAt)
                .ToList();
            var page = hits.Skip(start).Take(50).ToList();
            return Task.FromResult(new ConfluencePage<ConfluenceContent>(page, start + page.Count < hits.Count ? (start + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null));
        }
    }

    // ---------- Building the site ----------

    public ConfluenceDocument AddPage(string id, string title, string ownerId, string space = "ENG")
    {
        var doc = new ConfluenceDocument(id, title, $"/spaces/{space}/pages/{id}/{Uri.EscapeDataString(title.Replace(' ', '+'))}", ownerId, space);
        Documents[id] = doc;
        return doc;
    }

    public static string PageUrl(ConfluenceDocument doc) => $"{SiteUrl}/wiki{doc.WebUi}";

    public static string Mention(string accountId) => $"""<ac:link><ri:user ri:account-id="{accountId}" /></ac:link>""";

    public ConfluenceTask AddTask(string id, ConfluenceDocument page, string assignee, string creator, string text, DateTimeOffset created, DateTimeOffset? due = null)
    {
        var task = new ConfluenceTask(id, page.Id, null, "incomplete", $"<ac:task-id>{id}</ac:task-id><ac:task-status>incomplete</ac:task-status><ac:task-body>{text}</ac:task-body>",
            creator, assignee, null, created, created, due, null);
        lock (Tasks) Tasks.Add(task);
        return task;
    }

    public void CompleteTask(string id, string by, DateTimeOffset at)
    {
        lock (Tasks)
        {
            var i = Tasks.FindIndex(t => t.Id == id);
            Tasks[i] = Tasks[i] with { Status = "complete", CompletedBy = by, CompletedAt = at, UpdatedAt = at };
        }
    }

    /// <summary>A comment on <paramref name="page"/>; <paramref name="ancestors"/> are its parent comments, root first.</summary>
    public ConfluenceContent AddComment(string id, ConfluenceDocument page, string author, string body, DateTimeOffset at, params string[] ancestors)
    {
        var user = Users[author];
        var comment = new ConfluenceContent(id, "comment", "Re: " + page.Title, $"{page.WebUi}?focusedCommentId={id}#comment-{id}", $"<p>{body}</p>",
            user, at, user, at, page.Id, "page", ancestors, page.SpaceKey);
        lock (Content) Content.Add(comment);
        return comment;
    }

    public ConfluenceContent EditPage(ConfluenceDocument page, string editor, string body, DateTimeOffset at)
    {
        var user = Users[editor];
        var content = new ConfluenceContent(page.Id, "page", page.Title, page.WebUi, body, Users[page.OwnerId!], at.AddDays(-3), user, at, null, null, [], page.SpaceKey);
        lock (Content)
        {
            Content.RemoveAll(c => c.Id == page.Id);
            Content.Add(content);
        }

        return content;
    }

    private string Use(string accessToken)
    {
        TokensUsed.Enqueue(accessToken);
        if (RefusedAccessTokens.Contains(accessToken))
        {
            throw new AtlassianAuthException("401");
        }

        return AccountOf(accessToken);
    }

    /// <summary>"at-acc-maya-3" → "acc-maya".</summary>
    private static string AccountOf(string token)
    {
        var body = token[3..];
        return body[..body.LastIndexOf('-')];
    }
}
