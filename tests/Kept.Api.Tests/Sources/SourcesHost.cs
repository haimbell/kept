using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Fireflies;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Twenty;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>The API with fake Google, Twenty and Fireflies clients (no test ever calls them for real) over the class's database.</summary>
internal sealed class SourcesHost
{
    private SourcesHost(KeptApiFactory factory)
    {
        Base = factory;
        App = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Google:ClientId", "test-client");
            b.UseSetting("Google:ClientSecret", "test-secret");
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IGoogleClient>(Google);
                s.AddSingleton<ITwentyClient>(Twenty);
                s.AddSingleton<IFirefliesClient>(Fireflies);
            });
        });
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakeGoogle Google { get; } = new();
    public FakeTwenty Twenty { get; } = new();
    public FakeFireflies Fireflies { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static SourcesHost For(KeptApiFactory factory) => new(factory);

    public HttpClient Client() => App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = Client();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>Dana: the setup admin (and manager).</summary>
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

    /// <summary>Runs <paramref name="work"/> in a scope of the fake-backed app, as background code would (org set).</summary>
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

    /// <summary>Runs the Google OAuth flow in the person's own browser (their client keeps the nonce cookie).</summary>
    /// <param name="another">"Add another account": Google's chooser, not the Kept email.</param>
    /// <param name="reconnect">Reconnect this account.</param>
    public async Task<HttpResponseMessage> ConnectGoogleAsync(HttpClient client, string product, string account, bool consent = true, bool another = false, string? reconnect = null)
    {
        var start = await client.PostAsJsonAsync("/api/connections/google/start", new { product, consent, another, account = reconnect }, Ct);
        start.EnsureSuccessStatusCode();
        var url = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
        var state = FakeGoogle.StateOf(url);
        return await client.GetAsync($"/api/connections/google/callback?code={Uri.EscapeDataString("code:" + account)}&state={Uri.EscapeDataString(state)}", Ct);
    }

    public static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
}
