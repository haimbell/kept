using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Confluence;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Confluence;

/// <summary>The API with a fake Atlassian (no test ever calls Atlassian) and an Atlassian app configured.</summary>
internal sealed class ConfluenceHost
{
    private ConfluenceHost(KeptApiFactory factory)
    {
        Base = factory;
        App = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Atlassian:ClientId", "test-client");
            b.UseSetting("Atlassian:ClientSecret", "test-secret");
            b.ConfigureTestServices(s => s.AddSingleton<IConfluenceClient>(Atlassian));
        });
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakeConfluence Atlassian { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static ConfluenceHost For(KeptApiFactory factory) => new(factory);

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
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

    public Task AsOrgAsync(Func<IServiceProvider, KeptDbContext, Task> work) => AsOrgAsync<int>(async (sp, db) => { await work(sp, db); return 0; });

    /// <summary>Runs the Atlassian OAuth flow in the person's own browser (their client keeps the nonce cookie).</summary>
    public async Task<HttpResponseMessage> ConnectAsync(HttpClient client, string accountId, string? site = null)
    {
        var start = await client.PostAsJsonAsync("/api/connections/confluence/start", new { consent = true, site }, Ct);
        start.EnsureSuccessStatusCode();
        var url = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
        return await client.GetAsync($"{ConfluenceOAuthModule.CallbackPath}?code={Uri.EscapeDataString("code:" + accountId)}&state={Uri.EscapeDataString(FakeConfluence.StateOf(url))}", Ct);
    }

    /// <summary>Connects and returns the connection's id.</summary>
    public async Task<Guid> ConnectedAsync(HttpClient client, Guid userId, string accountId)
    {
        var callback = await ConnectAsync(client, accountId);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/settings/connections?connected=confluence", callback.Headers.Location?.OriginalString);
        return await AsOrgAsync((_, db) => db.Connections.Where(c => c.UserId == userId && c.Provider == SignalProviders.Confluence).Select(c => c.Id).SingleAsync(Ct));
    }

    public async Task<JsonElement> SyncAsync(HttpClient client, Guid connectionId)
    {
        var response = await client.PostAsync($"/api/connections/{connectionId}/sync", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error");
    }

    public Task<List<IncomingSignal>> SignalsAsync(Guid userId) =>
        AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.UserId == userId && s.Provider == SignalProviders.Confluence).OrderBy(s => s.OccurredAt).ToListAsync(Ct));

    public Task<Connection> ConnectionAsync(Guid id) => AsOrgAsync((_, db) => db.Connections.AsNoTracking().SingleAsync(c => c.Id == id, Ct));

    public Task<ConfluenceCredentials> CredentialsAsync(Guid id) => AsOrgAsync(async (sp, db) =>
    {
        var c = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == id, Ct);
        return ConfluenceCredentials.FromJson(sp.GetRequiredService<ISecretProtector>().Unprotect(c.CredentialsCiphertext!));
    });
}
