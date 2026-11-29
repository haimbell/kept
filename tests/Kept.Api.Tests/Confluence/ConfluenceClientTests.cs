using System.Net;
using System.Text;
using Kept.Api.Sources.Confluence;
using Microsoft.Extensions.Options;

namespace Kept.Api.Tests.Confluence;

/// <summary>The HTTP client against a canned handler (never Atlassian): 429 backoff, parsing, CQL; and the storage-text rules.</summary>
public sealed class ConfluenceClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Canned(params Func<HttpRequestMessage, HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        private int _next;
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri} {request.Headers.Authorization}");
            return Task.FromResult(answers[Math.Min(_next++, answers.Length - 1)](request));
        }
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage TooMany(int? retryAfter)
    {
        var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter is { } s) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(s));
        return r;
    }

    private static (ConfluenceHttpClient Client, Canned Handler, List<TimeSpan> Waits) Client(params Func<HttpRequestMessage, HttpResponseMessage>[] answers)
    {
        var handler = new Canned(answers);
        var waits = new List<TimeSpan>();
        var client = new ConfluenceHttpClient(new HttpClient(handler), Options.Create(new AtlassianOptions { ClientId = "id", ClientSecret = "secret", MaxRetryWaitSeconds = 30 }), TimeProvider.System)
        {
            Delay = (d, _) => { waits.Add(d); return Task.CompletedTask; },
        };
        return (client, handler, waits);
    }

    private static readonly ConfluenceSiteRef Site = new("cloud-1", "https://acme.atlassian.net");

    private const string TasksJson = """
        {"results":[{"id":"77","pageId":"1001","status":"incomplete","body":{"storage":{"value":"<ac:task-body>Send tiers</ac:task-body>"}},
          "createdBy":"acc-dana","assignedTo":"acc-maya","createdAt":"2026-11-23T08:00:00.000Z","updatedAt":"2026-11-23T09:00:00.000Z","dueAt":"2026-11-25T15:00:00.000Z"}],
         "_links":{"next":"/wiki/api/v2/tasks?assigned-to=acc-maya&cursor=abc%3D%3D"}}
        """;

    [Fact]
    public async Task A_429_is_waited_out_as_Retry_After_says_then_the_request_goes_through()
    {
        var (client, handler, waits) = Client(_ => TooMany(3), _ => TooMany(null), _ => Json(TasksJson));
        var page = await client.TasksAsync(Site, "at-1", "acc-maya", "incomplete", null, Ct);

        Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(2)], waits);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.EndsWith("Bearer at-1", r, StringComparison.Ordinal));
        Assert.Contains("api.atlassian.com/ex/confluence/cloud-1/wiki/api/v2/tasks?assigned-to=acc-maya&status=incomplete", handler.Requests[0], StringComparison.Ordinal);

        var task = Assert.Single(page.Items);
        Assert.Equal(("77", "1001", "acc-maya", false), (task.Id, task.PageId, task.AssignedTo, task.Complete));
        Assert.Equal(DateTimeOffset.Parse("2026-11-25T15:00:00Z", System.Globalization.CultureInfo.InvariantCulture), task.DueAt);
        Assert.Equal("abc==", page.Next);
    }

    [Fact]
    public async Task A_long_or_endless_429_stops_the_sync_instead_of_blocking_it()
    {
        var (longWait, _, waits) = Client(_ => TooMany(600));
        var e = await Assert.ThrowsAsync<AtlassianRateLimitedException>(() => longWait.TasksAsync(Site, "at-1", "acc", "incomplete", null, Ct));
        Assert.Equal(TimeSpan.FromMinutes(10), e.RetryAfter);
        Assert.Empty(waits);

        var (endless, handler, backoff) = Client(_ => TooMany(null));
        await Assert.ThrowsAsync<AtlassianRateLimitedException>(() => endless.TasksAsync(Site, "at-1", "acc", "incomplete", null, Ct));
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], backoff);
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task Refresh_returns_the_rotated_pair_and_a_refused_grant_is_an_auth_error()
    {
        var (client, handler, _) = Client(
            _ => Json("""{"access_token":"at-2","refresh_token":"rt-2","expires_in":3600,"scope":"read:me offline_access"}"""),
            _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"invalid_grant"}""") });
        var token = await client.RefreshAsync("rt-1", Ct);
        Assert.Equal(("at-2", "rt-2", 3600), (token.AccessToken, token.RefreshToken, token.ExpiresInSeconds));
        Assert.Contains("POST https://auth.atlassian.com/oauth/token", handler.Requests[0], StringComparison.Ordinal);
        await Assert.ThrowsAsync<AtlassianAuthException>(() => client.RefreshAsync("rt-1", Ct));
    }

    [Fact]
    public async Task Search_parses_comments_with_their_page_and_thread_and_an_unauthorised_token_throws()
    {
        const string search = """
            {"results":[{"content":{"id":"c2","type":"comment","title":"Re: Launch",
              "body":{"storage":{"value":"<p>hi</p>"}},
              "history":{"createdBy":{"accountId":"acc-dan","displayName":"Dan","accountType":"atlassian"},"createdDate":"2026-11-23T08:00:00.000Z"},
              "version":{"by":{"accountId":"acc-dan","displayName":"Dan"},"when":"2026-11-23T08:05:00.000Z"},
              "container":{"id":"2001","type":"page"},
              "ancestors":[{"id":"c1","type":"comment"}],
              "space":{"key":"ENG"},
              "_links":{"webui":"/spaces/ENG/pages/2001/Launch?focusedCommentId=c2#comment-c2"}}}],
             "start":0,"limit":50,"size":1,"_links":{"next":"/rest/api/search?next=true"}}
            """;
        var (client, handler, _) = Client(_ => Json(search), _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var query = new ConfluenceQuery(["comment"], DateTimeOffset.Parse("2026-11-23T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.UtcNow);
        var page = await client.SearchAsync(Site, "at-1", query, 0, Ct);

        var c = Assert.Single(page.Items);
        Assert.Equal(("c2", "2001", "page", "ENG"), (c.Id, c.ContainerId, c.ContainerType, c.SpaceKey));
        Assert.Equal(["c1"], c.Ancestors);
        Assert.Equal(("acc-dan", "Dan"), (c.CreatedBy!.AccountId, c.CreatedBy.Name));
        Assert.Equal("1", page.Next);
        Assert.Contains("wiki/rest/api/search?cql=", handler.Requests[0], StringComparison.Ordinal);

        await Assert.ThrowsAsync<AtlassianAuthException>(() => client.SearchAsync(Site, "at-1", query, 1, Ct));
    }

    [Fact]
    public void Cql_reads_the_window_in_the_persons_time_zone_and_only_asks_for_their_mentions_when_told()
    {
        var from = DateTimeOffset.Parse("2026-11-23T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(
            "type in (comment) AND lastmodified >= \"2026/11/23 10:00\" ORDER BY lastmodified ASC",
            ConfluenceHttpClient.Cql(new ConfluenceQuery(["comment"], from, from.AddHours(1), TimeZone: "Asia/Jerusalem")));
        // Time zone unknown: widened by a day (the connector filters exactly).
        Assert.Equal(
            "type in (page, blogpost) AND lastmodified >= \"2026/11/22 08:00\" AND mention = currentUser() ORDER BY lastmodified ASC",
            ConfluenceHttpClient.Cql(new ConfluenceQuery(["page", "blogpost"], from, from.AddHours(1), MentionsMe: true)));
    }

    [Theory]
    [InlineData("<p>Hello <ac:link><ri:user ri:account-id=\"acc-1\" /></ac:link>, see &amp; sign</p>", "Hello @Maya , see & sign")]
    [InlineData("<ac:task-id>9</ac:task-id><ac:task-status>incomplete</ac:task-status><ac:task-body>Send tiers by <time datetime=\"2026-11-25\" /></ac:task-body>", "Send tiers by 2026-11-25")]
    [InlineData("<p>Ask <ri:user ri:account-id=\"acc-x\" /></p><p>today</p>", "Ask @someone today")]
    public void Storage_becomes_plain_text_with_mentions_named(string storage, string text) =>
        Assert.Equal(text, ConfluenceText.ToText(storage, id => id == "acc-1" ? "Maya" : null));

    [Fact]
    public void Mentions_are_read_from_user_links_and_the_snippet_stays_short_around_the_mention()
    {
        Assert.True(ConfluenceText.Mentions("<ac:link><ri:user ri:account-id=\"acc-1\"/></ac:link>", "acc-1"));
        Assert.False(ConfluenceText.Mentions("<p>acc-1</p>", "acc-1"));

        var text = string.Concat(Enumerable.Repeat("filler ", 100)) + "@Maya please check" + string.Concat(Enumerable.Repeat(" tail", 100));
        var snippet = ConfluenceText.Snippet(text, "@Maya")!;
        Assert.True(snippet.Length <= ConfluenceText.SnippetLength + 2);
        Assert.Contains("@Maya please check", snippet);
        Assert.StartsWith("…", snippet);
        Assert.Null(ConfluenceText.Snippet(""));
    }

    [Fact]
    public void The_site_named_at_start_is_matched_by_id_address_or_host()
    {
        IReadOnlyList<AtlassianSite> sites = [new("c1", "https://acme.atlassian.net", "Acme", []), new("c2", "https://beta.atlassian.net", "Beta", [])];
        Assert.Equal("c2", ConfluenceOAuthModule.PickSite(sites, "beta.atlassian.net")?.Id);
        Assert.Equal("c2", ConfluenceOAuthModule.PickSite(sites, "https://BETA.atlassian.net/wiki")?.Id);
        Assert.Equal("c1", ConfluenceOAuthModule.PickSite(sites, "c1")?.Id);
        Assert.Null(ConfluenceOAuthModule.PickSite(sites, "gamma.atlassian.net"));
        Assert.Null(ConfluenceOAuthModule.PickSite(sites, null));
    }
}
