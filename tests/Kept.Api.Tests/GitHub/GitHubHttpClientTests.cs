using System.Net;
using System.Text;
using Kept.Api.Sources.GitHub;

namespace Kept.Api.Tests.GitHub;

/// <summary>The HTTP client against a canned handler (never GitHub): an error keeps GitHub's own reason.</summary>
public sealed class GitHubHttpClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Canned(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public async Task A_422_carries_githubs_message_and_each_error_message()
    {
        const string body = """
            {"message":"Validation Failed","errors":[{"message":" Query must include 'is:issue' or 'is:pull-request' ","resource":"Search","field":"q","code":"invalid"}],
             "documentation_url":"https://docs.github.com/v3/search/","status":"422"}
            """;
        var client = new GitHubHttpClient(new HttpClient(new Canned(HttpStatusCode.UnprocessableEntity, body)));
        var e = await Assert.ThrowsAsync<GitHubApiException>(() => client.SearchAsync("gho_x", "assignee:@me", 1, Ct));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, e.Status);
        Assert.Equal("GitHub answered 422 for /search/issues: Validation Failed. Query must include 'is:issue' or 'is:pull-request'.", e.Message);
    }

    [Theory]
    [InlineData("", "GitHub answered 500 for /search/issues.")]
    [InlineData("<html>oops</html>", "GitHub answered 500 for /search/issues.")]
    [InlineData("""{"message":"Server Error"}""", "GitHub answered 500 for /search/issues: Server Error.")]
    public async Task A_body_without_a_reason_still_says_what_failed(string body, string expected)
    {
        var client = new GitHubHttpClient(new HttpClient(new Canned(HttpStatusCode.InternalServerError, body)));
        var e = await Assert.ThrowsAsync<GitHubApiException>(() => client.SearchAsync("gho_x", "is:issue assignee:@me", 1, Ct));
        Assert.Equal(expected, e.Message);
    }

    [Fact]
    public async Task An_issue_read_by_polling_keeps_how_it_was_closed()
    {
        const string body = """
            {"number":80,"title":"Old export","html_url":"https://github.com/halden/api/issues/80","state":"closed","state_reason":"not_planned",
             "repository_url":"https://api.github.com/repos/halden/api","created_at":"2026-12-01T09:00:00Z","closed_at":"2026-12-02T09:00:00Z"}
            """;
        var client = new GitHubHttpClient(new HttpClient(new Canned(HttpStatusCode.OK, body)));
        var issue = await client.IssueAsync("gho_x", "halden/api", 80, Ct);
        Assert.Equal(("not_planned", false, "not_planned"), (issue!.StateReason, issue.Completed, GitHubSignals.ClosedAs(issue)));
    }
}
