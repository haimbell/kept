using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace Kept.Api.Tests;

/// <summary>
/// Behind Caddy (the production compose overlay) TLS ends at the proxy, so Kept sees plain http. With
/// ASPNETCORE_FORWARDEDHEADERS_ENABLED (KEPT_BEHIND_PROXY) the addresses Kept builds from the request, such as OAuth
/// redirect URIs and the MCP metadata, use the scheme and host the browser used.
/// </summary>
public sealed class ForwardedHeadersTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage AsCaddySendsIt()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/oauth-protected-resource");
        request.Headers.Host = "kept.example.com";
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        return request;
    }

    [Fact]
    public async Task Behind_the_proxy_the_public_address_is_https()
    {
        using var client = factory.WithWebHostBuilder(b => b.UseSetting("FORWARDEDHEADERS_ENABLED", "true")).CreateClient();

        var response = await client.SendAsync(AsCaddySendsIt(), Ct);
        var metadata = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal("https://kept.example.com/mcp", metadata.GetProperty("resource").GetString());
    }

    [Fact]
    public async Task Without_the_setting_forwarded_headers_are_ignored()
    {
        using var client = factory.CreateClient();

        var response = await client.SendAsync(AsCaddySendsIt(), Ct);
        var metadata = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal("http://kept.example.com/mcp", metadata.GetProperty("resource").GetString());
    }
}
