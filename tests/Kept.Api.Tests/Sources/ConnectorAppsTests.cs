using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources;
using Kept.Api.Sources.Slack;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Connector apps set up from the web: the admin saves the Slack app, Google client or Atlassian app; secrets are
/// encrypted and never returned; the environment wins per field; and OAuth start, the provider catalog, the sync path
/// and Slack Events verification use the saved app at once, without a restart. No test calls a provider: the real
/// clients only build authorize URLs here.
/// </summary>
public sealed class ConnectorAppsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private const string GoogleId = "1234-abc.apps.googleusercontent.com";
    private const string GoogleSecret = "GOCSPX-very-secret-value";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpClient> AdminAsync(WebApplicationFactory<Program> app, KeptApiFactory factory)
    {
        await factory.ManagerAsync();
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await client.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<JsonElement> AppAsync(HttpClient client, string key)
    {
        var all = await client.GetFromJsonAsync<JsonElement>("/api/connector-apps", Ct);
        return all.EnumerateArray().Single(a => a.GetProperty("key").GetString() == key);
    }

    private static async Task<bool> CatalogConfiguredAsync(HttpClient client, string key)
    {
        var catalog = await client.GetFromJsonAsync<JsonElement>("/api/sources/providers", Ct);
        return catalog.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("key").GetString() == key).GetProperty("configured").GetBoolean();
    }

    private static string? Query(string url, string name) =>
        new Uri(url).Query.TrimStart('?').Split('&').Select(kv => kv.Split('=', 2)).Where(kv => kv[0] == name).Select(kv => Uri.UnescapeDataString(kv[1])).FirstOrDefault();

    [Fact]
    public async Task An_admin_saves_the_google_client_it_works_at_once_and_the_secret_never_comes_back()
    {
        var admin = await AdminAsync(factory, factory);
        await admin.DeleteAsync("/api/connector-apps/google", Ct);

        var before = await AppAsync(admin, "google");
        Assert.False(before.GetProperty("configured").GetBoolean());
        Assert.False(before.GetProperty("hasSecret").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("sources").GetProperty("clientId").ValueKind);
        Assert.EndsWith("/api/connections/google/callback", before.GetProperty("redirectUri").GetString());
        Assert.Contains(before.GetProperty("scopes").EnumerateArray(), s => s.GetString() == "https://www.googleapis.com/auth/gmail.readonly");
        Assert.Equal(["google-calendar", "gmail", "gmail-shared"], before.GetProperty("providers").EnumerateArray().Select(p => p.GetString()).ToArray());
        Assert.False(await CatalogConfiguredAsync(admin, "google"));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/connections/google/start", new { product = "calendar", consent = true }, Ct)).StatusCode);

        // Validation: a secret pasted into the id box, a missing secret, a signing secret Google doesn't have.
        var bad = await admin.PutAsJsonAsync("/api/connector-apps/google", new { clientId = "GOCSPX-oops", clientSecret = GoogleSecret }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True((await bad.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("clientId", out _));
        var noSecret = await admin.PutAsJsonAsync("/api/connector-apps/google", new { clientId = GoogleId }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noSecret.StatusCode);
        Assert.True((await noSecret.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("clientSecret", out _));
        var signing = await admin.PutAsJsonAsync("/api/connector-apps/google", new { clientId = GoogleId, clientSecret = GoogleSecret, signingSecret = "abc" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, signing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/connector-apps/jira", new { clientId = "x", clientSecret = "y" }, Ct)).StatusCode);

        var saved = await admin.PutAsJsonAsync("/api/connector-apps/google", new { clientId = GoogleId, clientSecret = GoogleSecret }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedBody = await saved.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(GoogleSecret, savedBody, StringComparison.Ordinal);
        var app = await AppAsync(admin, "google");
        Assert.True(app.GetProperty("configured").GetBoolean());
        Assert.True(app.GetProperty("hasSecret").GetBoolean());
        Assert.Equal(GoogleId, app.GetProperty("clientId").GetString());
        Assert.Equal("database", app.GetProperty("sources").GetProperty("clientId").GetString());
        Assert.Equal("database", app.GetProperty("sources").GetProperty("clientSecret").GetString());
        Assert.DoesNotContain(GoogleSecret, await admin.GetStringAsync("/api/connector-apps", Ct), StringComparison.Ordinal);

        // Encrypted at rest.
        await factory.AsOrgAsync(async (db, _) =>
        {
            var row = await db.ConnectorApps.AsNoTracking().SingleAsync(a => a.Key == "google", Ct);
            Assert.NotNull(row.ClientSecretCiphertext);
            Assert.DoesNotContain(GoogleSecret, row.ClientSecretCiphertext, StringComparison.Ordinal);
        });

        // No restart: the catalog flips, and OAuth start sends the saved client id.
        Assert.True(await CatalogConfiguredAsync(admin, "google"));
        var start = await admin.PostAsJsonAsync("/api/connections/google/start", new { product = "calendar", consent = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var url = (await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!;
        Assert.Equal(GoogleId, Query(url, "client_id"));

        // An empty secret keeps the saved one; a new id replaces the old.
        const string otherId = "5678-xyz.apps.googleusercontent.com";
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connector-apps/google", new { clientId = otherId, clientSecret = "" }, Ct)).StatusCode);
        app = await AppAsync(admin, "google");
        Assert.Equal(otherId, app.GetProperty("clientId").GetString());
        Assert.True(app.GetProperty("hasSecret").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/connector-apps/google", Ct)).StatusCode);
        Assert.False((await AppAsync(admin, "google")).GetProperty("configured").GetBoolean());
        Assert.False(await CatalogConfiguredAsync(admin, "google"));
    }

    [Fact]
    public async Task The_environment_wins_per_field_and_its_fields_are_read_only()
    {
        var admin = await AdminAsync(factory, factory);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connector-apps/atlassian", new { clientId = "dbClientId", clientSecret = "db-secret" }, Ct)).StatusCode);

        var withEnv = factory.WithWebHostBuilder(b => b.UseSetting("Atlassian:ClientId", "envClientId"));
        var envAdmin = await AdminAsync(withEnv, factory);
        var app = await AppAsync(envAdmin, "atlassian");
        Assert.Equal("envClientId", app.GetProperty("clientId").GetString());
        Assert.Equal("environment", app.GetProperty("sources").GetProperty("clientId").GetString());
        Assert.Equal("database", app.GetProperty("sources").GetProperty("clientSecret").GetString());
        Assert.True(app.GetProperty("configured").GetBoolean());

        var conflict = await envAdmin.PutAsJsonAsync("/api/connector-apps/atlassian", new { clientId = "another", clientSecret = "x" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var problem = await conflict.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("setByEnvironment", problem.GetProperty("error").GetString());
        Assert.Equal(["clientId"], problem.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).ToArray());
        // The secret alone may still be saved.
        Assert.Equal(HttpStatusCode.OK, (await envAdmin.PutAsJsonAsync("/api/connector-apps/atlassian", new { clientSecret = "db-secret-2" }, Ct)).StatusCode);

        var start = await envAdmin.PostAsJsonAsync("/api/connections/confluence/start", new { consent = true }, Ct);
        Assert.Equal("envClientId", Query((await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!, "client_id"));

        // Delete clears what was saved; the environment's id stays, so the app is half set up.
        Assert.Equal(HttpStatusCode.NoContent, (await envAdmin.DeleteAsync("/api/connector-apps/atlassian", Ct)).StatusCode);
        app = await AppAsync(envAdmin, "atlassian");
        Assert.Equal("environment", app.GetProperty("sources").GetProperty("clientId").GetString());
        Assert.False(app.GetProperty("hasSecret").GetBoolean());
        Assert.False(app.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task A_saved_slack_app_starts_oauth_and_verifies_events_with_its_signing_secret()
    {
        var admin = await AdminAsync(factory, factory);
        await admin.DeleteAsync("/api/connector-apps/slack", Ct);
        var app = await AppAsync(admin, "slack");
        Assert.EndsWith(SlackEventsModule.Path, app.GetProperty("eventsUrl").GetString());
        Assert.False(app.GetProperty("hasSigningSecret").GetBoolean());

        var bad = await admin.PutAsJsonAsync("/api/connector-apps/slack", new { clientId = "not a slack id", clientSecret = "s" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connector-apps/slack",
            new { clientId = "111.222", clientSecret = "slack-db-secret", signingSecret = "slack-db-signing" }, Ct)).StatusCode);
        app = await AppAsync(admin, "slack");
        Assert.True(app.GetProperty("hasSigningSecret").GetBoolean());
        Assert.Equal("database", app.GetProperty("sources").GetProperty("signingSecret").GetString());
        Assert.True(await CatalogConfiguredAsync(admin, "slack"));
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/connections/slack", Ct)).GetProperty("eventsConfigured").GetBoolean());

        var start = await admin.PostAsJsonAsync("/api/connections/slack/start", new { consent = true }, Ct);
        Assert.Equal("111.222", Query((await start.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("url").GetString()!, "client_id"));

        async Task<HttpStatusCode> PostEventAsync(string secret)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new { type = "url_verification", challenge = "c1" });
            var ts = factory.Clock.GetUtcNow().ToUnixTimeSeconds();
            using var request = new HttpRequestMessage(HttpMethod.Post, SlackEventsModule.Path) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("X-Slack-Request-Timestamp", ts.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-Slack-Signature", SlackEventsModule.Sign(secret, ts, body));
            return (await factory.CreateClient().SendAsync(request, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await PostEventAsync("slack-db-signing"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostEventAsync("forged"));
    }

    [Fact]
    public async Task Background_code_in_the_org_sees_the_saved_app_through_the_options()
    {
        var admin = await AdminAsync(factory, factory);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connector-apps/slack",
            new { clientId = "333.444", clientSecret = "sync-secret" }, Ct)).StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        var options = scope.ServiceProvider.GetRequiredService<IOptions<SlackOptions>>();
        // No org in scope (an anonymous request): the environment only, which has nothing here.
        Assert.False(options.Value.Enabled);
        using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId))
        {
            Assert.Equal(("333.444", "sync-secret"), (options.Value.ClientId, options.Value.ClientSecret));
            Assert.Equal(7, options.Value.LookbackDays);
        }
    }

    [Fact]
    public async Task Only_admins_see_or_change_connector_apps()
    {
        var (member, _) = await factory.MemberAsync("apps.member@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/connector-apps", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync("/api/connector-apps/slack", new { clientId = "1.2", clientSecret = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/connector-apps/slack", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/connector-apps", Ct)).StatusCode);
    }

    private static async Task<HttpClient> AdminAtAsync(WebApplicationFactory<Program> app, KeptApiFactory factory, string baseUrl)
    {
        await factory.ManagerAsync();
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(baseUrl) });
        (await client.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static string ValueOf(JsonElement assist, string label) =>
        assist.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("label").GetProperty("en").GetString() == label).GetProperty("value").GetString()!;

    [Fact]
    public async Task The_slack_assist_is_a_manifest_link_with_the_exact_user_scopes_and_the_install_s_redirect()
    {
        var admin = await AdminAtAsync(factory, factory, "https://kept.example.com");
        var assist = (await AppAsync(admin, "slack")).GetProperty("assist");
        Assert.Equal("manifestLink", assist.GetProperty("kind").GetString());

        var url = assist.GetProperty("url").GetString()!;
        Assert.StartsWith("https://api.slack.com/apps?new_app=1&manifest_json=", url, StringComparison.Ordinal);
        var manifest = JsonDocument.Parse(Query(url, "manifest_json")!).RootElement;

        Assert.Equal("Kept", manifest.GetProperty("display_information").GetProperty("name").GetString());
        Assert.Equal(["https://kept.example.com/api/connections/slack/callback"],
            manifest.GetProperty("oauth_config").GetProperty("redirect_urls").EnumerateArray().Select(u => u.GetString()).ToArray());
        var scopes = manifest.GetProperty("oauth_config").GetProperty("scopes");
        Assert.Equal(SlackScopes.All, scopes.GetProperty("user").EnumerateArray().Select(x => x.GetString()!).ToArray());
        // Reading is only ever as the person. The bot can only DM (chat:write, im:write), and nobody can write to it.
        Assert.Equal(["chat:write", "im:write"], scopes.GetProperty("bot").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.True(manifest.GetProperty("features").GetProperty("app_home").GetProperty("messages_tab_read_only_enabled").GetBoolean());
        Assert.Equal("Kept", manifest.GetProperty("features").GetProperty("bot_user").GetProperty("display_name").GetString());
        var settings = manifest.GetProperty("settings");
        // A public https address: Slack can deliver the buttons' clicks.
        Assert.Equal("https://kept.example.com/api/hooks/slack/interactivity", settings.GetProperty("interactivity").GetProperty("request_url").GetString());
        Assert.False(settings.GetProperty("socket_mode_enabled").GetBoolean());
        // Slack checks the events URL while it creates the app, before Kept has the signing secret: a later step adds it.
        Assert.False(settings.TryGetProperty("event_subscriptions", out _));

        Assert.Equal("https://kept.example.com/api/connections/slack/callback", ValueOf(assist, "Redirect URL"));
        Assert.Equal("https://kept.example.com/api/hooks/slack/events", ValueOf(assist, "Events request URL"));
        Assert.Equal(string.Join(", ", SlackScopes.All), ValueOf(assist, "User token scopes"));
        Assert.Equal("message.im, message.mpim, message.channels, message.groups", ValueOf(assist, "User events"));
        Assert.Equal("Kept", ValueOf(assist, "App name"));
        Assert.Equal("chat:write, im:write", ValueOf(assist, "Bot token scopes"));
        Assert.Equal("https://kept.example.com/api/hooks/slack/interactivity", ValueOf(assist, "Interactivity request URL"));
        Assert.All(assist.GetProperty("steps").EnumerateArray(), s => Assert.False(string.IsNullOrWhiteSpace(s.GetProperty("he").GetString())));
    }

    [Fact]
    public async Task The_google_and_atlassian_assists_are_guided_with_deep_links_and_the_install_s_urls()
    {
        var admin = await AdminAtAsync(factory, factory, "https://kept.example.com");

        var google = (await AppAsync(admin, "google")).GetProperty("assist");
        Assert.Equal("guided", google.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, google.GetProperty("startPath").ValueKind);
        var steps = string.Join("\n", google.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("en").GetString()));
        Assert.Contains("https://console.cloud.google.com/projectcreate", steps, StringComparison.Ordinal);
        Assert.Contains("https://console.cloud.google.com/apis/library/calendar-json.googleapis.com", steps, StringComparison.Ordinal);
        Assert.Contains("https://console.cloud.google.com/apis/library/gmail.googleapis.com", steps, StringComparison.Ordinal);
        Assert.Contains("https://console.cloud.google.com/apis/credentials/oauthclient", steps, StringComparison.Ordinal);
        Assert.Contains("Internal", steps, StringComparison.Ordinal);
        Assert.Equal("https://kept.example.com/api/connections/google/callback", ValueOf(google, "Authorized redirect URI"));
        Assert.Contains("https://www.googleapis.com/auth/gmail.readonly", ValueOf(google, "Scopes"), StringComparison.Ordinal);

        var atlassian = (await AppAsync(admin, "atlassian")).GetProperty("assist");
        Assert.Equal("guided", atlassian.GetProperty("kind").GetString());
        Assert.Equal("https://developer.atlassian.com/console/myapps/", atlassian.GetProperty("url").GetString());
        Assert.Equal("https://kept.example.com/api/connections/confluence/callback", ValueOf(atlassian, "Callback URL"));
        Assert.Equal("read:me", ValueOf(atlassian, "User identity scope"));
        var confluence = ValueOf(atlassian, "Confluence scopes").Split(' ');
        Assert.Contains("read:task:confluence", confluence);
        Assert.Contains("search:confluence", confluence);
        Assert.DoesNotContain("offline_access", confluence);
        Assert.DoesNotContain("read:me", confluence);

        // The admin's provider catalog carries the same assist.
        var catalog = await admin.GetFromJsonAsync<JsonElement>("/api/sources/providers", Ct);
        var slack = catalog.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "slack");
        Assert.Equal("manifestLink", slack.GetProperty("assist").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task A_redirect_override_wins_in_the_assist_and_the_manifest()
    {
        const string redirect = "https://public.example.org/api/connections/slack/callback";
        var withEnv = factory.WithWebHostBuilder(b => b.UseSetting("Slack:RedirectUri", redirect));
        var admin = await AdminAtAsync(withEnv, factory, "http://localhost");
        var assist = (await AppAsync(admin, "slack")).GetProperty("assist");
        Assert.Equal(redirect, ValueOf(assist, "Redirect URL"));
        var manifest = JsonDocument.Parse(Query(assist.GetProperty("url").GetString()!, "manifest_json")!).RootElement;
        Assert.Equal(redirect, manifest.GetProperty("oauth_config").GetProperty("redirect_urls")[0].GetString());
    }
}
