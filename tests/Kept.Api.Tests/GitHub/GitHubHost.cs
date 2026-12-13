using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kept.Api.Sources.GitHub;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.GitHub;

/// <summary>The API with the fake GitHub (no test ever calls GitHub) over the class's database, reached at a public URL.</summary>
internal sealed partial class GitHubHost
{
    public const string PublicUrl = "https://kept.example.com";

    private GitHubHost(KeptApiFactory factory)
    {
        Base = factory;
        GitHub.Now = factory.Clock.GetUtcNow;
        App = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("GitHub:PublicUrl", PublicUrl);
            b.ConfigureTestServices(s => s.AddSingleton<IGitHubClient>(GitHub));
        });
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakeGitHub GitHub { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static GitHubHost For(KeptApiFactory factory) => new(factory);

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

    [GeneratedRegex("action=\"([^\"]+)\"")]
    private static partial Regex FormAction();

    [GeneratedRegex("name=\"manifest\" value=\"([^\"]+)\"")]
    private static partial Regex ManifestField();

    /// <summary>The manifest page: where its form posts, and the manifest it posts.</summary>
    public static (string Action, JsonElement Manifest) ReadPage(string html) =>
        (WebUtility.HtmlDecode(FormAction().Match(html).Groups[1].Value),
         JsonDocument.Parse(WebUtility.HtmlDecode(ManifestField().Match(html).Groups[1].Value)).RootElement.Clone());

    public static string StateOf(string url) => Sources.FakeGoogle.StateOf(url);

    /// <summary>The admin's one click: start, GitHub creates the App, the callback stores it. Returns the callback's answer.</summary>
    public async Task<HttpResponseMessage> CreateAppAsync(HttpClient admin, string code = "manifest-code")
    {
        GitHub.ManifestCodes.Add(code);
        var page = await admin.GetAsync(GitHubAppModule.StartPath, Ct);
        page.EnsureSuccessStatusCode();
        var (action, _) = ReadPage(await page.Content.ReadAsStringAsync(Ct));
        return await admin.GetAsync($"{GitHubAppModule.ManifestCallbackPath}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(StateOf(action))}", Ct);
    }

    /// <summary>The person's GitHub user authorization, as GitHub user <paramref name="login"/>.</summary>
    public async Task<HttpResponseMessage> ConnectAsync(HttpClient client, string login, bool consent = true)
    {
        var start = await client.PostAsJsonAsync("/api/connections/github/start", new { consent }, Ct);
        if (!start.IsSuccessStatusCode) return start;
        var url = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
        return await client.GetAsync($"{GitHubOAuthModule.CallbackPath}?code={Uri.EscapeDataString("code:" + login)}&state={Uri.EscapeDataString(StateOf(url))}", Ct);
    }

    public async Task<Guid> ConnectedAsync(HttpClient client, string login)
    {
        var response = await ConnectAsync(client, login);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/settings/connections?connected=github", response.Headers.Location?.OriginalString);
        var connections = await client.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        return connections.GetProperty("mine").EnumerateArray().Single(c => c.GetProperty("provider").GetString() == "github").GetProperty("id").GetGuid();
    }

    /// <summary>A webhook delivery as GitHub sends it; <paramref name="secret"/> null sends no signature.</summary>
    public async Task<HttpResponseMessage> DeliverAsync(string eventName, object payload, string? secret = FakeGitHub.WebhookSecret)
    {
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        using var request = new HttpRequestMessage(HttpMethod.Post, GitHubWebhookModule.Path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-GitHub-Event", eventName);
        request.Headers.Add("X-GitHub-Delivery", Guid.NewGuid().ToString());
        request.Headers.Add("X-GitHub-Hook-Installation-Target-Type", "integration");
        request.Headers.Add("X-GitHub-Hook-Installation-Target-ID", FakeGitHub.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (secret is not null) request.Headers.Add("X-Hub-Signature-256", GitHubWebhookModule.Sign(secret, body));
        return await Client().SendAsync(request, Ct);
    }

    public async Task<JsonElement> SyncAsync(HttpClient client, Guid connectionId)
    {
        var response = await client.PostAsync($"/api/connections/{connectionId}/sync", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public async Task<List<JsonElement>> IncomingAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/incoming?provider=github&pageSize=100", Ct)).GetProperty("items").EnumerateArray()];

    // ---------- Payloads, shaped like GitHub's ----------

    public static object User(GitHubUser u) => new { id = u.Id, login = u.Login, type = u.Bot ? "Bot" : "User" };

    public static object Repo(string fullName) => new { full_name = fullName, name = fullName.Split('/')[1], owner = new { login = fullName.Split('/')[0] } };

    public static object Installation => new { id = 4242L };

    public static object IssueObject(GitHubIssue i, string? state = null) => new
    {
        number = i.Number,
        title = i.Title,
        html_url = i.Url,
        state = state ?? (i.Closed ? "closed" : "open"),
        body = i.Body,
        user = i.Author is null ? null : User(i.Author),
        assignees = i.Assignees.Select(User).ToArray(),
        requested_reviewers = i.RequestedReviewers.Select(User).ToArray(),
        created_at = i.CreatedAt,
        updated_at = i.UpdatedAt,
        closed_at = i.ClosedAt,
        merged_at = i.MergedAt,
        merged = i.MergedAt is not null,
        state_reason = i.StateReason,
    };
}
