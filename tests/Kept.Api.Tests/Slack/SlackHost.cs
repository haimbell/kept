using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Slack;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Slack;

/// <summary>The API with the fake Slack workspace (no test ever calls Slack) over the class's database.</summary>
internal sealed class SlackHost
{
    public const string SigningSecret = "test-signing-secret";

    private SlackHost(KeptApiFactory factory)
    {
        Base = factory;
        Slack.Now = factory.Clock.GetUtcNow;
        App = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Slack:ClientId", "slack-client");
            b.UseSetting("Slack:ClientSecret", "slack-secret");
            b.UseSetting("Slack:SigningSecret", SigningSecret);
            b.ConfigureTestServices(s => s.AddSingleton<ISlackClient>(Slack));
        });
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakeSlack Slack { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static SlackHost For(KeptApiFactory factory) => new(factory);

    public HttpClient Client() => App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = Client();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    public async Task<HttpClient> AdminAsync()
    {
        await Base.ManagerAsync();
        return await LoginAsync("dana@example.com");
    }

    public async Task<(HttpClient Client, Guid Id)> MemberAsync(string email)
    {
        var (_, id) = await Base.MemberAsync(email);
        return (await LoginAsync(email), id);
    }

    public async Task<T> AsOrgAsync<T>(Func<IServiceProvider, KeptDbContext, Task<T>> work)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId))
        {
            var result = await work(scope.ServiceProvider, db);
            await db.SaveChangesAsync(Ct);
            return result;
        }
    }

    /// <summary>The Slack OAuth flow in the person's own browser, as Slack user <paramref name="slackUser"/>.</summary>
    public async Task<HttpResponseMessage> ConnectAsync(HttpClient client, string slackUser, bool consent = true)
    {
        var start = await client.PostAsJsonAsync("/api/connections/slack/start", new { consent }, Ct);
        if (!start.IsSuccessStatusCode) return start;
        var url = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
        var state = Sources.FakeGoogle.StateOf(url);
        return await client.GetAsync($"/api/connections/slack/callback?code={Uri.EscapeDataString("code:" + slackUser)}&state={Uri.EscapeDataString(state)}", Ct);
    }

    /// <summary>Connects and returns the connection id.</summary>
    public async Task<Guid> ConnectedAsync(HttpClient client, string slackUser)
    {
        var response = await ConnectAsync(client, slackUser);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/settings/connections?connected=slack", response.Headers.Location?.OriginalString);
        var connections = await client.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        return connections.GetProperty("mine").EnumerateArray().Single(c => c.GetProperty("provider").GetString() == "slack").GetProperty("id").GetGuid();
    }

    public async Task<JsonElement> SyncAsync(HttpClient client, Guid connectionId)
    {
        var response = await client.PostAsync($"/api/connections/{connectionId}/sync", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public async Task<List<JsonElement>> IncomingAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/incoming?provider=slack&pageSize=100", Ct)).GetProperty("items").EnumerateArray()];
}
