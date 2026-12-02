using System.Globalization;
using System.Text.Json;
using Kept.Api.Sources;
using Kept.Api.Sources.Confluence;
using Kept.Api.Sources.GitHub;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Slack;
using Kept.Api.Sources.Twenty;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Tasks.Details;

/// <summary>Gmail (own mailbox or shared inbox): the latest message from outside in the thread, its sender, subject and text.</summary>
public sealed class GmailDetails(IGoogleClient google, TimeProvider clock) : ISourceDetails
{
    public IReadOnlyCollection<string> Providers { get; } = [Kept.Api.Sources.Providers.Gmail, SignalProviders.SharedGmail];

    public async Task<SourceContentDto?> ReadAsync(SourceRef source, ConnectorSession session, CancellationToken ct)
    {
        if (source.ThreadId is not { Length: > 0 } threadId)
        {
            return null;
        }

        // Google's refresh tokens don't rotate: refreshing here can't break the sync's.
        var (creds, token) = await GoogleCredentials.AccessAsync(session, google, clock, ct);
        var thread = await google.GetThreadAsync(token, threadId, ct);
        if (thread.Messages.Count == 0)
        {
            return null;
        }

        var mailbox = creds.Email.ToLowerInvariant();
        var ordered = thread.Messages.OrderBy(m => m.InternalDateMs).ToList();
        var shown = ordered.LastOrDefault(m => MailAddress.Parse(m.Headers.GetValueOrDefault("From")).Email != mailbox) ?? ordered[^1];
        var from = MailAddress.Parse(shown.Headers.GetValueOrDefault("From"));
        var text = await google.GetMessageTextAsync(token, shown.Id, SourceDetailsLimits.MaxText, ct) ?? shown.Snippet;
        var replied = ordered.Any(m => m.InternalDateMs > shown.InternalDateMs && MailAddress.Parse(m.Headers.GetValueOrDefault("From")).Email == mailbox);
        return new SourceContentDto(
            source.Provider, "email", "live",
            shown.Headers.GetValueOrDefault("Subject") ?? source.Title,
            replied ? "replied" : null,
            from.Name is { Length: > 0 } name ? $"{name} <{from.Email}>" : from.Email,
            DateTimeOffset.FromUnixTimeMilliseconds(shown.InternalDateMs),
            text, source.Url,
            Replies: ordered.Count - 1);
    }
}

/// <summary>Slack: the thread's first message (rendered, names resolved) and how many replies it has.</summary>
public sealed class SlackDetails(ISlackClient slack, TimeProvider clock) : ISourceDetails
{
    public IReadOnlyCollection<string> Providers { get; } = [SignalProviders.Slack];

    public async Task<SourceContentDto?> ReadAsync(SourceRef source, ConnectorSession session, CancellationToken ct)
    {
        // "C0123:1732800000.123456"
        if (source.ThreadId?.Split(':', 2) is not [var channel, var ts] || channel.Length == 0 || ts.Length == 0)
        {
            return null;
        }

        var creds = SlackCredentials.FromJson(session.Credentials);
        if (creds.RefreshToken is not null && creds.ExpiresAt <= clock.GetUtcNow().AddMinutes(1))
        {
            throw new SourceTokenExpiredException();
        }

        var page = await slack.RepliesAsync(creds.Call, channel, ts, null, null, ct);
        if (page.Items.Count == 0)
        {
            return null;
        }

        var first = page.Items[0];
        var names = new Dictionary<string, string?>();
        async Task<string?> NameAsync(string id)
        {
            if (!names.TryGetValue(id, out var name) && names.Count < 6)
            {
                name = (await slack.UserAsync(creds.Call, id, ct))?.Display;
                names[id] = name;
            }

            return name;
        }

        foreach (var id in SlackText.MentionedUsers(first.Text).Take(5))
        {
            await NameAsync(id);
        }

        var author = first.User is { } u ? await NameAsync(u) : null;
        var (text, _) = SlackText.Render(first.Text, id => names.GetValueOrDefault(id));
        return new SourceContentDto(
            source.Provider, "message", "live", source.Title, null, author ?? source.From, SlackTs.Time(first.Ts),
            text.Length == 0 ? source.Snippet : SlackText.Clip(text, SourceDetailsLimits.MaxText), source.Url,
            Channel: source.Channel, Replies: page.Items.Count - 1);
    }
}

/// <summary>GitHub: the issue or PR's title, state, labels, assignees, review state and the start of its description.</summary>
public sealed class GitHubDetails(IGitHubClient github, TimeProvider clock) : ISourceDetails
{
    public IReadOnlyCollection<string> Providers { get; } = [SignalProviders.GitHub];

    /// <summary>"owner/repo#42" from a thread id, else from an issue or PR address.</summary>
    public static (string Repo, int Number)? Parse(string? thread, string? url)
    {
        if (thread?.Split('#') is [var repo, var n] && repo.Contains('/') && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return (repo, number);
        }

        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Trim('/').Split('/') is [var owner, var name, "issues" or "pull", var num, ..]
            && int.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out var fromUrl))
        {
            return ($"{owner}/{name}".ToLowerInvariant(), fromUrl);
        }

        return null;
    }

    public async Task<SourceContentDto?> ReadAsync(SourceRef source, ConnectorSession session, CancellationToken ct)
    {
        if (Parse(source.ThreadId, source.Url) is not { } at)
        {
            return null;
        }

        var creds = GitHubCredentials.FromJson(session.Credentials);
        if (creds.ExpiresAt is { } expires && expires <= clock.GetUtcNow().AddMinutes(1))
        {
            // GitHub rotates the refresh token: only the sync refreshes it.
            throw new SourceTokenExpiredException();
        }

        var issue = await github.IssueAsync(creds.AccessToken, at.Repo, at.Number, ct);
        if (issue is null)
        {
            return null;
        }

        string? review = null;
        if (issue.PullRequest && !issue.Closed)
        {
            var reviews = await github.ReviewsAsync(creds.AccessToken, at.Repo, at.Number, ct);
            // Each reviewer's latest say counts; a plain comment doesn't change an earlier approval.
            var latest = reviews.Where(r => r.Author is not null && r.State is "APPROVED" or "CHANGES_REQUESTED")
                .GroupBy(r => r.Author!.Login).Select(g => g.OrderBy(r => r.SubmittedAt).Last().State).ToList();
            review = latest.Contains("CHANGES_REQUESTED") ? "changesRequested"
                : latest.Contains("APPROVED") ? "approved"
                : issue.RequestedReviewers.Count > 0 ? "waiting"
                : reviews.Count > 0 ? "commented" : null;
        }

        var state = issue.Merged ? "merged" : issue.Closed ? "closed" : "open";
        static string Who(GitHubUser u) => u.Name is { Length: > 0 } n ? $"{n} (@{u.Login})" : "@" + u.Login;
        return new SourceContentDto(
            source.Provider, issue.PullRequest ? "pullRequest" : "issue", "live",
            $"{issue.Title} · {issue.Repo}#{issue.Number}", state, issue.Author is { } a ? Who(a) : null, issue.CreatedAt,
            GitHubText.Excerpt(issue.Body, SourceDetailsLimits.MaxText), issue.Url,
            Channel: issue.Repo,
            Labels: issue.Labels ?? [],
            Assignees: [.. issue.Assignees.Select(Who)],
            Review: review,
            Reviewers: [.. issue.RequestedReviewers.Select(Who)]);
    }
}

/// <summary>Confluence: an inline task's text, status and due date, or a page's title.</summary>
public sealed class ConfluenceDetails(IConfluenceClient confluence, TimeProvider clock) : ISourceDetails
{
    public IReadOnlyCollection<string> Providers { get; } = [SignalProviders.Confluence];

    public async Task<SourceContentDto?> ReadAsync(SourceRef source, ConnectorSession session, CancellationToken ct)
    {
        var creds = ConfluenceCredentials.FromJson(session.Credentials);
        if (creds.AccessToken is not { } token || creds.AccessTokenExpiresAt <= clock.GetUtcNow().AddMinutes(1))
        {
            // Atlassian rotates the refresh token on every refresh: only the sync refreshes it.
            throw new SourceTokenExpiredException();
        }

        if (creds.SiteRef is not { } site)
        {
            return null;
        }

        if (source.ExternalId.StartsWith(ConfluenceConnector.Ids.Task, StringComparison.Ordinal))
        {
            var task = await confluence.TaskAsync(site, token, source.ExternalId[ConfluenceConnector.Ids.Task.Length..], ct);
            if (task is null)
            {
                return null;
            }

            var text = ConfluenceText.ToText(task.Body);
            var fields = task.DueAt is { } due ? new List<SourceFieldDto> { new("due", due.ToString("O", CultureInfo.InvariantCulture)) } : [];
            return new SourceContentDto(source.Provider, "task", "live", source.Title, task.Complete ? "complete" : "open", source.From, task.CreatedAt,
                text.Length == 0 ? source.Snippet : ConfluenceText.Clip(text, SourceDetailsLimits.MaxText), source.Url, source.Channel, Fields: fields);
        }

        var pageId = source.ThreadId is { } t && t.StartsWith(ConfluenceConnector.Ids.Page, StringComparison.Ordinal) ? t[ConfluenceConnector.Ids.Page.Length..] : null;
        var doc = pageId is null ? null : await confluence.DocumentAsync(site, token, pageId, blogPost: false, ct);
        // There is no page body reader: the panel shows the page's title and the line Kept kept.
        return new SourceContentDto(source.Provider, "page", "live", doc?.Title ?? source.Title, null, source.From, source.At, source.Snippet, source.Url,
            doc?.SpaceKey ?? source.Channel);
    }
}

/// <summary>Twenty: a task assigned in the CRM (its title, status, due date and body), else the company's record, a few fields people look at before a call.</summary>
public sealed class TwentyDetails(ITwentyClient twenty) : ISourceDetails
{
    public IReadOnlyCollection<string> Providers { get; } = [Kept.Api.Sources.Providers.Twenty];

    public async Task<SourceContentDto?> ReadAsync(SourceRef source, ConnectorSession session, CancellationToken ct)
    {
        var settings = TwentySettings.FromJson(session.Credentials);
        if (source.ExternalId.StartsWith(TwentyTasks.IdPrefix, StringComparison.Ordinal))
        {
            return await TaskAsync(source, settings, source.ExternalId[TwentyTasks.IdPrefix.Length..], ct);
        }

        if (source.ExternalId.StartsWith(TwentyTickets.IdPrefix, StringComparison.Ordinal) || source.ExternalId.StartsWith(TwentyTickets.AssignPrefix, StringComparison.Ordinal))
        {
            return await TicketAsync(source, settings, TwentyTickets.RecordId(source.ExternalId), ct);
        }

        var record = await twenty.GetAsync(settings, "companies", source.ExternalId, ct);
        if (record is not { } r)
        {
            return null;
        }

        var fields = new List<SourceFieldDto>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new SourceFieldDto(label, value.Trim()));
        }

        Add("domain", Path(r, "domainName", "primaryLinkUrl") ?? Str(r, "domainName"));
        Add("employees", r.TryGetProperty("employees", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetRawText() : null);
        Add("city", Path(r, "address", "addressCity"));
        Add("country", Path(r, "address", "addressCountry"));
        if (r.TryGetProperty("annualRecurringRevenue", out var arr) && arr.ValueKind == JsonValueKind.Object
            && arr.TryGetProperty("amountMicros", out var micros) && micros.ValueKind == JsonValueKind.Number && micros.GetDouble() > 0)
        {
            Add("arr", $"{micros.GetDouble() / 1_000_000:N0} {Str(arr, "currencyCode")}".Trim());
        }

        Add("linkedin", Path(r, "linkedinLink", "primaryLinkUrl"));
        var name = Str(r, "name") ?? source.Title;
        return new SourceContentDto(source.Provider, "company", "live", name, null, null, null, null,
            settings.RecordUrl("company", source.ExternalId), Fields: fields);
    }

    private async Task<SourceContentDto?> TaskAsync(SourceRef source, TwentySettings settings, string id, CancellationToken ct)
    {
        if (await twenty.GetAsync(settings, "tasks", id, ct) is not { } task)
        {
            return null;
        }

        var body = Path(task, "bodyV2", "markdown") ?? Str(task, "body");
        var state = Str(task, "status") switch { "DONE" => "complete", "IN_PROGRESS" => "In progress", "TODO" => "open", _ => null };
        var fields = Str(task, "dueAt") is { Length: > 0 } due && DateTimeOffset.TryParse(due, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dueAt)
            ? new List<SourceFieldDto> { new("due", dueAt.ToString("O", CultureInfo.InvariantCulture)) }
            : [];
        return new SourceContentDto(source.Provider, "task", "live", Str(task, "title") ?? source.Title, state, source.From,
            Str(task, "createdAt") is { } c && DateTimeOffset.TryParse(c, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : source.At,
            string.IsNullOrWhiteSpace(body) ? source.Snippet : IntakeRules.Clip(body.Trim(), SourceDetailsLimits.MaxText),
            settings.RecordUrl("task", id), source.Channel, Fields: fields);
    }

    /// <summary>A support ticket, read live: where it stands, why it was triaged so, and the conversation.</summary>
    private async Task<SourceContentDto?> TicketAsync(SourceRef source, TwentySettings settings, string id, CancellationToken ct)
    {
        if (await twenty.GetAsync(settings, TwentyTickets.ObjectName, id, ct) is not { } ticket)
        {
            return null;
        }

        var fields = new List<SourceFieldDto>();
        foreach (var (label, value) in new[] { ("triage", Str(ticket, "triage")), ("waitingOn", Str(ticket, "waitingOn")), ("why", Str(ticket, "triageReason")) })
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new SourceFieldDto(label, value.Trim()));
        }

        var text = Path(ticket, "conversation", "markdown") ?? Str(ticket, "lastMessage");
        var state = Str(ticket, "status") switch { "SOLVED" or "CLOSED" => "complete", { } s => s.ToLowerInvariant(), _ => null };
        return new SourceContentDto(source.Provider, "ticket", "live", Str(ticket, "name") ?? source.Title, state, source.From, source.At,
            string.IsNullOrWhiteSpace(text) ? source.Snippet : IntakeRules.Clip(text.Trim(), SourceDetailsLimits.MaxText),
            Path(ticket, "zendeskUrl", "primaryLinkUrl") ?? settings.RecordUrl(TwentyTickets.ObjectNameSingular, id), source.Channel, Fields: fields);
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Path(JsonElement e, string a, string b) => e.TryGetProperty(a, out var v) && v.ValueKind == JsonValueKind.Object ? Str(v, b) : null;
}
