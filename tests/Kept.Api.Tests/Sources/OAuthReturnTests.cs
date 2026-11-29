using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// The setup wizard starts a connection with <c>returnTo</c> so the provider's callback lands back in the wizard.
/// Only the exact allow-listed paths are honoured; anything else (another site, a protocol-relative URL, a path
/// with tricks in it) lands on Settings → Connections, so the callback can't be used as an open redirect.
/// </summary>
public sealed class OAuthReturnTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    [Theory]
    [InlineData("/setup/connect", "/setup/connect")]
    [InlineData("/settings/connections", "/settings/connections")]
    [InlineData(null, "/settings/connections")]
    [InlineData("", "/settings/connections")]
    [InlineData("https://evil.example/setup/connect", "/settings/connections")]
    [InlineData("//evil.example", "/settings/connections")]
    [InlineData("/\\evil.example", "/settings/connections")]
    [InlineData("/setup/connect/../../evil", "/settings/connections")]
    [InlineData("/setup/connect?x=1", "/settings/connections")]
    [InlineData("/SETUP/CONNECT", "/settings/connections")]
    [InlineData("/today", "/settings/connections")]
    [InlineData("javascript:alert(1)", "/settings/connections")]
    public void Only_allow_listed_paths_are_kept(string? returnTo, string expected) =>
        Assert.Equal(expected, OAuthReturn.Resolve(returnTo));

    private async Task<string?> ConnectAsync(HttpClient client, object body, string account)
    {
        var start = await client.PostAsJsonAsync("/api/connections/google/start", body, Ct);
        start.EnsureSuccessStatusCode();
        var url = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
        var state = FakeGoogle.StateOf(url);
        var done = await client.GetAsync($"/api/connections/google/callback?code={Uri.EscapeDataString("code:" + account)}&state={Uri.EscapeDataString(state)}", Ct);
        return done.Headers.Location?.ToString();
    }

    [Fact]
    public async Task The_callback_returns_to_the_wizard_when_it_was_started_there()
    {
        var (client, _) = await _host.MemberAsync("noa.return@example.com");

        Assert.Equal("/setup/connect?connected=calendar",
            await ConnectAsync(client, new { product = "calendar", consent = false, returnTo = "/setup/connect" }, "noa.return@example.com"));
    }

    [Fact]
    public async Task A_foreign_return_address_falls_back_to_connections()
    {
        var (client, _) = await _host.MemberAsync("eli.return@example.com");

        Assert.Equal("/settings/connections?connected=calendar",
            await ConnectAsync(client, new { product = "calendar", consent = false, returnTo = "https://evil.example/" }, "eli.return@example.com"));
        Assert.Equal("/settings/connections?connected=calendar",
            await ConnectAsync(client, new { product = "calendar", consent = false }, "eli.return@example.com"));
    }

    [Fact]
    public async Task A_refusal_also_goes_back_to_where_it_started()
    {
        var (client, _) = await _host.MemberAsync("ori.return@example.com");

        // The person unticks the permission on Google's screen.
        _host.Google.DeclinedScopes.Add("ori.declined@example.com");
        Assert.Equal("/setup/connect?google=scope",
            await ConnectAsync(client, new { product = "gmail", consent = true, returnTo = "/setup/connect" }, "ori.declined@example.com"));
    }
}
