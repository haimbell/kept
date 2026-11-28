using System.Net;
using System.Net.Http.Json;

namespace Kept.Api.Tests;

public sealed class SetupAndAuthTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static readonly object ValidSetup = new
    {
        orgName = "Halden Group",
        mode = "organisation",
        displayName = "Dana Levi",
        email = "dana@example.com",
        password = "correct-horse-battery",
        language = "he",
        timeZone = "Europe/Malta",
    };

    [Fact]
    public async Task Health_endpoints_answer()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Invalid_setup_is_rejected_with_field_errors()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/setup", new
        {
            orgName = "",
            mode = "team",
            displayName = "Dana",
            email = "dana@example.com",
            password = "x",
            language = "fr",
            timeZone = "Mars/Olympus",
        }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        foreach (var field in new[] { "orgName", "mode", "language", "timeZone" })
        {
            Assert.Contains(field, body);
        }
    }

    [Fact]
    public async Task Setup_runs_once_then_login_and_logout_work()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = factory.CreateClient();

        Assert.True((await client.GetFromJsonAsync<SetupStatus>("/api/setup", ct))!.NeedsSetup);

        var created = await client.PostAsJsonAsync("/api/setup", ValidSetup, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var me = await client.GetFromJsonAsync<Me>("/api/me", ct);
        Assert.Equal("Dana Levi", me!.DisplayName);
        Assert.Equal("he", me.Language);
        Assert.Equal("organisation", me.Org.Mode);
        Assert.Contains("admin", me.Roles);

        Assert.False((await client.GetFromJsonAsync<SetupStatus>("/api/setup", ct))!.NeedsSetup);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/setup", ValidSetup, ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", ct)).StatusCode);

        var wrong = await client.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = "wrong-password" }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var right = await client.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = "correct-horse-battery" }, ct);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", ct)).StatusCode);
    }

    [Fact]
    public async Task Unknown_api_routes_are_404_not_the_web_app()
    {
        var response = await factory.CreateClient().GetAsync("/api/nope", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed record SetupStatus(bool NeedsSetup);

    private sealed record Org(Guid Id, string Name, string Mode);

    private sealed record Me(Guid Id, string DisplayName, string Email, string Language, string TimeZone, string[] Roles, Org Org);
}
