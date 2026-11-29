using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kept.Api.Sources.Sync;
using Kept.Api.Sources.Twenty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// A Twenty that Kept reaches at one address and people open at another (an in-cluster service behind a public host):
/// API calls go to the workspace address, links to the link address; without one, links follow the workspace address.
/// </summary>
public sealed class TwentyLinkUrlTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private const string Internal = "http://twenty-server.twenty.svc.cluster.local:3000";

    [Fact]
    public async Task Kept_calls_the_workspace_address_and_links_open_at_the_link_address()
    {
        var admin = await _host.AdminAsync();
        await _host.MemberAsync("maya.twenty.links@example.com");
        _host.Twenty.Records["workspaceMembers"] = ["""{"id":"m-maya","name":{"firstName":"Maya","lastName":"Cohen"},"userEmail":"maya.twenty.links@example.com"}"""];
        _host.Twenty.Records["tasks"] =
        [
            """
            {"id":"t1","title":"Send the renewal quote","status":"TODO","dueAt":null,"assigneeId":"m-maya",
             "createdAt":"2026-12-06T10:00:00.000Z","updatedAt":"2026-12-06T11:00:00.000Z","deletedAt":null,"taskTargets":[]}
            """,
        ];

        foreach (var bad in new[] { "not a url", "ftp://crm.example.com", "/object" })
        {
            var refused = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = Internal, apiKey = "k", linkUrl = bad }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.True((await SourcesHost.Json(refused)).GetProperty("errors").TryGetProperty("linkUrl", out _));
        }

        var saved = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = Internal, apiKey = "k", linkUrl = " https://crm.example.com/ " }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await SourcesHost.Json(saved);
        Assert.Equal((Internal, "https://crm.example.com"), (body.GetProperty("twenty").GetProperty("baseUrl").GetString(), body.GetProperty("twenty").GetProperty("linkUrl").GetString()));

        await _host.App.Services.GetRequiredService<SyncService>().RunDueAsync(Ct);
        Assert.NotEmpty(_host.Twenty.BaseUrlsUsed);
        Assert.All(_host.Twenty.BaseUrlsUsed, u => Assert.Equal(Internal, u));
        var url = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.AsNoTracking().Where(s => s.Provider == "twenty" && s.ExternalId == "task:t1").Select(s => s.Url).SingleAsync(Ct));
        Assert.Equal("https://crm.example.com/object/task/t1", url);

        // Cleared: links follow the workspace address again.
        var cleared = await admin.PutAsJsonAsync("/api/connections/twenty", new { baseUrl = Internal, linkUrl = "" }, Ct);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await SourcesHost.Json(cleared)).GetProperty("twenty").GetProperty("linkUrl").ValueKind);
    }

    [Theory]
    [InlineData("https://api.twenty.com", null, "https://app.twenty.com/object/company/c1")]
    [InlineData("https://crm.example.com/", "", "https://crm.example.com/object/company/c1")]
    [InlineData(Internal, "https://crm.example.com/", "https://crm.example.com/object/company/c1")]
    [InlineData("https://api.twenty.com", "https://acme.twenty.com", "https://acme.twenty.com/object/company/c1")]
    public void Links_use_the_link_address_when_set_else_the_workspace_address(string baseUrl, string? linkUrl, string expected)
    {
        var settings = new TwentySettings(baseUrl, "k", null, null, LinkUrl: linkUrl);
        Assert.Equal(expected, settings.RecordUrl("company", "c1"));
        Assert.Equal(expected, TwentyLinks.Record(settings.AppUrl, "company", "c1"));
    }

    [Fact]
    public void Settings_saved_before_link_addresses_existed_link_from_the_workspace_address() =>
        Assert.Equal("https://crm.example/object/task/t1", TwentySettings.FromJson("""{"baseUrl":"https://crm.example","apiKey":"k","tierField":null,"tierMap":null}""").RecordUrl("task", "t1"));

    private sealed class Canned(string json) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task The_http_client_calls_the_workspace_address_not_the_link_address()
    {
        var handler = new Canned("""{"data":{"companies":[],"company":{"id":"c1"}}}""");
        var client = new TwentyHttpClient(new HttpClient(handler));
        var settings = new TwentySettings(Internal, "k", null, null, LinkUrl: "https://crm.example.com");

        await client.ListAsync(settings, "companies", null, Ct);
        await client.GetAsync(settings, "companies", "c1", Ct);

        Assert.Equal([$"{Internal}/rest/companies?limit=60", $"{Internal}/rest/companies/c1"], handler.Requests);
    }
}
