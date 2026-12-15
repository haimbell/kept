using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.GitHub;
using Kept.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.GitHub;

/// <summary>
/// GitHub end to end over the fake: the App created in one click from Kept's manifest (state bound to the admin,
/// secrets stored encrypted), installations tracked from webhooks and the App JWT, each person's identity through the
/// App's user authorization, signed webhooks mapped to signals (unknown people ignored), done in GitHub suggesting
/// done, and the polling fallback.
/// </summary>
public sealed class GitHubTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly GitHubHost _host = GitHubHost.For(factory);

    private FakeGitHub GitHub => _host.GitHub;

    private DateTimeOffset Now => factory.Clock.GetUtcNow();

    /// <summary>The org's App, created through the manifest flow by Dana (admin).</summary>
    private async Task<HttpClient> AppAsync()
    {
        factory.NextMondayMorning();
        var admin = await _host.AdminAsync();
        var done = await _host.CreateAppAsync(admin, "code-" + Guid.NewGuid().ToString("N"));
        Assert.Equal($"https://github.com/apps/{FakeGitHub.Slug}/installations/new", done.Headers.Location?.OriginalString);
        return admin;
    }

    /// <summary>A Kept member who connected GitHub as <paramref name="login"/>.</summary>
    private async Task<(HttpClient Client, Guid Id, GitHubUser Me, Guid Connection)> PersonAsync(string login, long githubId)
    {
        await AppAsync();
        var me = GitHub.Person(githubId, login, login + " Cohen");
        var (client, id) = await _host.MemberAsync($"{login}@example.com");
        return (client, id, me, await _host.ConnectedAsync(client, login));
    }

    [Fact]
    public async Task The_manifest_page_posts_a_read_only_app_with_kepts_urls_and_only_admins_can_start_it()
    {
        factory.NextMondayMorning();
        var admin = await _host.AdminAsync();
        var page = await admin.GetAsync(GitHubAppModule.StartPath, Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("form-action https://github.com", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        var (action, manifest) = GitHubHost.ReadPage(await page.Content.ReadAsStringAsync(Ct));
        Assert.StartsWith("https://github.com/settings/apps/new?state=", action, StringComparison.Ordinal);

        Assert.Equal("Kept (Halden Group)", manifest.GetProperty("name").GetString());
        Assert.Equal(GitHubHost.PublicUrl, manifest.GetProperty("url").GetString());
        Assert.Equal(GitHubHost.PublicUrl + "/api/hooks/github", manifest.GetProperty("hook_attributes").GetProperty("url").GetString());
        Assert.True(manifest.GetProperty("hook_attributes").GetProperty("active").GetBoolean());
        Assert.Equal(GitHubHost.PublicUrl + "/api/connector-apps/github/manifest/callback", manifest.GetProperty("redirect_url").GetString());
        Assert.Equal([GitHubHost.PublicUrl + "/api/connections/github/callback"], manifest.GetProperty("callback_urls").EnumerateArray().Select(u => u.GetString()).ToArray());
        Assert.False(manifest.GetProperty("public").GetBoolean());
        Assert.False(manifest.GetProperty("request_oauth_on_install").GetBoolean());
        Assert.False(manifest.GetProperty("setup_on_update").GetBoolean());
        var permissions = manifest.GetProperty("default_permissions").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
        Assert.Equal(new Dictionary<string, string?> { ["issues"] = "read", ["pull_requests"] = "read", ["metadata"] = "read" }, permissions);
        Assert.All(permissions.Values, v => Assert.Equal("read", v));
        Assert.Equal(["issues", "issue_comment", "pull_request", "pull_request_review", "pull_request_review_comment"],
            manifest.GetProperty("default_events").EnumerateArray().Select(e => e.GetString()).ToArray());

        // An organisation owns the App when one is named; a malformed one is refused.
        var org = GitHubHost.ReadPage(await admin.GetStringAsync(GitHubAppModule.StartPath + "?org=halden", Ct));
        Assert.StartsWith("https://github.com/organizations/halden/settings/apps/new?state=", org.Action, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(GitHubAppModule.StartPath + "?org=bad%20org", Ct)).StatusCode);

        var (member, _) = await _host.MemberAsync("not.admin.github@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(GitHubAppModule.StartPath, Ct)).StatusCode);
    }

    [Fact]
    public void Without_a_public_url_the_manifest_has_no_webhook_and_kept_polls()
    {
        using var doc = JsonDocument.Parse(GitHubManifest.Build("Halden Group", "http://localhost:8080"));
        Assert.False(doc.RootElement.TryGetProperty("hook_attributes", out _));
        Assert.False(doc.RootElement.TryGetProperty("default_events", out _));
        Assert.Equal("http://localhost:8080/api/connections/github/callback", doc.RootElement.GetProperty("callback_urls")[0].GetString());
        Assert.False(GitHubManifest.IsPublic("http://192.168.1.20"));
        Assert.True(GitHubManifest.IsPublic("https://kept.example.com"));
        Assert.True(GitHubManifest.Name("A very long organisation name indeed, really").Length <= GitHubManifest.MaxName);
    }

    [Fact]
    public async Task The_conversion_callback_stores_the_app_encrypted_and_a_bad_state_stores_nothing()
    {
        factory.NextMondayMorning();
        var admin = await _host.AdminAsync();
        await admin.DeleteAsync("/api/connector-apps/github", Ct);

        // A forged or replayed state, or the right state in another browser (no nonce cookie): refused, nothing converted.
        GitHub.ManifestCodes.Add("forged-code");
        var forged = await admin.GetAsync($"{GitHubAppModule.ManifestCallbackPath}?code=forged-code&state=not-a-state", Ct);
        Assert.Equal("/settings/connections?github-app=invalid", forged.Headers.Location?.OriginalString);
        var page = await admin.GetStringAsync(GitHubAppModule.StartPath, Ct);
        var state = GitHubHost.StateOf(GitHubHost.ReadPage(page).Action);
        var otherBrowser = await _host.LoginAsync("dana@example.com");
        var stolen = await otherBrowser.GetAsync($"{GitHubAppModule.ManifestCallbackPath}?code=forged-code&state={Uri.EscapeDataString(state)}", Ct);
        Assert.Equal("/settings/connections?github-app=invalid", stolen.Headers.Location?.OriginalString);
        Assert.DoesNotContain("forged-code", GitHub.Conversions);
        Assert.Null(await _host.AsOrgAsync((_, db) => db.ConnectorApps.AsNoTracking().FirstOrDefaultAsync(a => a.Key == "github", Ct)));

        var done = await _host.CreateAppAsync(admin);
        Assert.Equal($"https://github.com/apps/{FakeGitHub.Slug}/installations/new", done.Headers.Location?.OriginalString);

        var (row, plain) = await _host.AsOrgAsync(async (sp, db) =>
        {
            var r = await db.ConnectorApps.AsNoTracking().SingleAsync(a => a.Key == "github", Ct);
            var secrets = sp.GetRequiredService<ISecretProtector>();
            return (r, (Secret: secrets.Unprotect(r.ClientSecretCiphertext!), Hook: secrets.Unprotect(r.SigningSecretCiphertext!), Pem: secrets.Unprotect(r.PrivateKeyCiphertext!)));
        });
        Assert.Equal((FakeGitHub.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture), FakeGitHub.Slug, FakeGitHub.ClientId), (row.AppId, row.Slug, row.ClientId));
        Assert.Equal((FakeGitHub.ClientSecret, FakeGitHub.WebhookSecret, FakeGitHub.Pem), plain);
        Assert.DoesNotContain(FakeGitHub.ClientSecret, row.ClientSecretCiphertext, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", row.PrivateKeyCiphertext, StringComparison.Ordinal);

        // A code is used once: the same state again is refused (the nonce cookie is gone).
        var again = await admin.GetAsync($"{GitHubAppModule.ManifestCallbackPath}?code=manifest-code&state={Uri.EscapeDataString(state)}", Ct);
        Assert.Equal("/settings/connections?github-app=invalid", again.Headers.Location?.OriginalString);

        // No secret ever comes back; the catalog says it's set up, with the manifest assist and the install link.
        var apps = await admin.GetStringAsync("/api/connector-apps", Ct);
        Assert.DoesNotContain(FakeGitHub.ClientSecret, apps, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeGitHub.WebhookSecret, apps, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", apps, StringComparison.Ordinal);
        var view = JsonDocument.Parse(apps).RootElement.EnumerateArray().Single(a => a.GetProperty("key").GetString() == "github");
        Assert.True(view.GetProperty("configured").GetBoolean());
        Assert.Equal(GitHubHost.PublicUrl + "/api/hooks/github", view.GetProperty("eventsUrl").GetString());
        var catalog = await admin.GetFromJsonAsync<JsonElement>("/api/sources/providers", Ct);
        var app = catalog.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "github");
        Assert.True(app.GetProperty("configured").GetBoolean());
        Assert.Equal("manifestPost", app.GetProperty("assist").GetProperty("kind").GetString());
        Assert.Equal(GitHubAppModule.StartPath, app.GetProperty("assist").GetProperty("startPath").GetString());
        Assert.Equal($"https://github.com/apps/{FakeGitHub.Slug}/installations/new", app.GetProperty("assist").GetProperty("url").GetString());
        var provider = catalog.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("provider").GetString() == "github");
        Assert.Equal(("github", "github", "/api/connections/github/start"),
            (provider.GetProperty("icon").GetString(), provider.GetProperty("app").GetString(), provider.GetProperty("connect").GetProperty("path").GetString()));
        Assert.Equal("Issues, PRs and review requests · read-only", provider.GetProperty("summary").GetProperty("en").GetString());

        // Nothing to paste: the GitHub App only comes from the manifest.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/connector-apps/github", new { clientId = "Iv1.x", clientSecret = "y" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Webhook_signatures_are_verified_valid_invalid_and_missing()
    {
        await AppAsync();
        var ping = new { zen = "Keep it logically awesome.", hook_id = 1 };
        Assert.Equal(HttpStatusCode.OK, (await _host.DeliverAsync("ping", ping)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.DeliverAsync("ping", ping, "the-wrong-secret")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.DeliverAsync("ping", ping, secret: null)).StatusCode);

        var body = "{\"a\":1}"u8.ToArray();
        var good = GitHubWebhookModule.Sign("s3cret", body);
        Assert.True(GitHubWebhookModule.Verify("s3cret", good, body));
        Assert.False(GitHubWebhookModule.Verify("s3cret", good, "{\"a\":2}"u8.ToArray()));
        Assert.False(GitHubWebhookModule.Verify("s3cret", "sha1=" + good[7..], body));
        Assert.False(GitHubWebhookModule.Verify("s3cret", null, body));
        Assert.False(GitHubWebhookModule.Verify("s3cret", "", body));
    }

    [Fact]
    public async Task Installations_are_tracked_from_webhooks_and_from_the_app_jwt()
    {
        var admin = await AppAsync();
        var created = await _host.DeliverAsync("installation", new
        {
            action = "created",
            installation = new { id = 7001L, account = new { login = "halden", type = "Organization" }, repository_selection = "selected" },
            repositories = new[] { new { full_name = "halden/billing" }, new { full_name = "halden/Portal" } },
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        await _host.DeliverAsync("installation_repositories", new
        {
            action = "added",
            installation = new { id = 7001L, account = new { login = "halden", type = "Organization" }, repository_selection = "selected" },
            repositories_added = new[] { new { full_name = "halden/renewals" } },
            repositories_removed = new[] { new { full_name = "halden/billing" } },
        });
        var view = await admin.GetFromJsonAsync<JsonElement>(GitHubAppModule.InstallationsPath, Ct);
        var one = view.GetProperty("installations").EnumerateArray().Single();
        Assert.Equal(("halden", 2), (one.GetProperty("account").GetString(), one.GetProperty("repositories").GetInt32()));
        Assert.Equal("1 org, 2 repos", view.GetProperty("summary").GetProperty("en").GetString());
        Assert.Equal($"https://github.com/apps/{FakeGitHub.Slug}/installations/new", view.GetProperty("installUrl").GetString());
        var repos = await _host.AsOrgAsync((_, db) => db.GitHubInstallations.AsNoTracking().Where(i => i.InstallationId == 7001).Select(i => i.Repositories).SingleAsync(Ct));
        Assert.Equal(["halden/portal", "halden/renewals"], repos);

        // The App JWT lists what GitHub says (no public URL needed): a second org shows up, the uninstalled one goes.
        GitHub.Installed.Add((new GitHubInstallationInfo(7001, "halden", "Organization", "selected", false), ["halden/portal", "halden/renewals", "halden/billing"]));
        GitHub.Installed.Add((new GitHubInstallationInfo(7002, "halden-labs", "Organization", "selected", false), ["halden-labs/forecast"]));
        var refreshed = await admin.PostAsync(GitHubAppModule.InstallationsPath + "/refresh", null, Ct);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal("2 orgs, 4 repos", (await refreshed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("summary").GetProperty("en").GetString());
        Assert.NotEmpty(GitHub.Jwts);
        var catalog = await admin.GetFromJsonAsync<JsonElement>("/api/sources/providers", Ct);
        var values = catalog.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "github").GetProperty("assist").GetProperty("values");
        Assert.Contains(values.EnumerateArray(), v => v.GetProperty("value").GetString() == "2 orgs, 4 repos");

        // GitHub's setup redirect after an install reads that installation with the JWT too.
        GitHub.Installed.Add((new GitHubInstallationInfo(7003, "maya-personal", "User", "all", false), ["maya-personal/notes"]));
        var setup = await _host.Client().GetAsync(GitHubAppModule.SetupPath + "?installation_id=7003&setup_action=install", Ct);
        Assert.Equal("/settings/connections?connected=github-app", setup.Headers.Location?.OriginalString);
        Assert.True(await _host.AsOrgAsync((_, db) => db.GitHubInstallations.AnyAsync(i => i.InstallationId == 7003, Ct)));

        await _host.DeliverAsync("installation", new { action = "deleted", installation = new { id = 7002L, account = new { login = "halden-labs", type = "Organization" } } });
        Assert.False(await _host.AsOrgAsync((_, db) => db.GitHubInstallations.AnyAsync(i => i.InstallationId == 7002, Ct)));
    }

    [Fact]
    public async Task Each_person_connects_their_own_github_and_one_account_speaks_for_one_person()
    {
        var (client, id, me, connection) = await PersonAsync("maya-gh", 1001);
        var stored = await _host.AsOrgAsync(async (sp, db) =>
        {
            var c = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == connection, Ct);
            var identity = await db.ExternalIdentities.AsNoTracking().SingleAsync(i => i.UserId == id && i.Provider == "github", Ct);
            return (c, identity, Creds: GitHubCredentials.FromJson(sp.GetRequiredService<ISecretProtector>().Unprotect(c.CredentialsCiphertext!)));
        });
        Assert.Equal(("1001", "maya-gh"), (stored.identity.ExternalUserId, stored.identity.Login));
        Assert.Equal((1001L, "maya-gh"), (stored.Creds.UserId, stored.Creds.Login));
        Assert.StartsWith("gho_maya-gh-", stored.Creds.AccessToken, StringComparison.Ordinal);
        Assert.DoesNotContain("gho_", stored.c.CredentialsCiphertext, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.BadRequest, (await _host.ConnectAsync(client, me.Login, consent: false)).StatusCode);
        var other = await _host.MemberAsync("other.github@example.com");
        Assert.Equal("/settings/connections?github=taken", (await _host.ConnectAsync(other.Client, me.Login)).Headers.Location?.OriginalString);

        // Disconnect revokes the grant on GitHub and forgets the identity.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/connections/{connection}", Ct)).StatusCode);
        Assert.Contains(stored.Creds.AccessToken, GitHub.Revoked);
        Assert.False(await _host.AsOrgAsync((_, db) => db.ExternalIdentities.AnyAsync(i => i.UserId == id && i.Provider == "github", Ct)));
    }

    [Fact]
    public async Task Assigned_review_requested_and_mentions_become_signals_and_close_merge_and_review_suggest_done()
    {
        var (client, noaId, me, _) = await PersonAsync("noa-gh", 1002);
        var dana = GitHub.Person(2001, "dana-gh", "Dana Levi");
        var stranger = GitHub.Person(9999, "stranger-gh");
        var repo = GitHubHost.Repo("halden/billing");

        var issue = FakeGitHub.Issue("halden/billing", 318, "Invoices show the old VAT number", dana, Now.AddMinutes(-30), assignees: [me]);
        Assert.Equal(HttpStatusCode.OK, (await _host.DeliverAsync("issues", new
        {
            action = "assigned", issue = GitHubHost.IssueObject(issue), assignee = GitHubHost.User(me), sender = GitHubHost.User(dana), repository = repo, installation = GitHubHost.Installation,
        })).StatusCode);

        var pr = FakeGitHub.Issue("halden/billing", 320, "Use the new VAT number on invoices", dana, Now.AddMinutes(-20), pr: true, reviewers: [me]);
        await _host.DeliverAsync("pull_request", new
        {
            action = "review_requested", pull_request = GitHubHost.IssueObject(pr), requested_reviewer = GitHubHost.User(me), sender = GitHubHost.User(dana), repository = repo,
        });

        await _host.DeliverAsync("issue_comment", new
        {
            action = "created",
            issue = GitHubHost.IssueObject(issue),
            comment = new { id = 77001L, html_url = issue.Url + "#issuecomment-77001", body = "@noa-gh can you check the **Brightpath** invoices too? `@not-a-mention`", user = GitHubHost.User(dana), created_at = Now.AddMinutes(-10) },
            sender = GitHubHost.User(dana),
            repository = repo,
        });

        // Unknown people (nobody connected them in Kept) are ignored.
        await _host.DeliverAsync("issues", new
        {
            action = "assigned", issue = GitHubHost.IssueObject(issue), assignee = GitHubHost.User(stranger), sender = GitHubHost.User(dana), repository = repo,
        });

        var items = await _host.IncomingAsync(client);
        Assert.Equal(3, items.Count);
        var assigned = items.Single(i => i.GetProperty("kind").GetString() == "assignedIssue");
        Assert.Equal(("Invoices show the old VAT number", "halden/billing", issue.Url), (assigned.GetProperty("title").GetString(), assigned.GetProperty("channel").GetString(), assigned.GetProperty("url").GetString()));
        Assert.Equal("created", assigned.GetProperty("outcome").GetString());
        var review = items.Single(i => i.GetProperty("kind").GetString() == "reviewRequest");
        var reviewTitle = await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.ExternalId == "review:halden/billing#320").Select(s => s.ActionTitle).SingleAsync(Ct));
        Assert.Equal("Review PR #320 · Use the new VAT number on invoices", reviewTitle);
        var mention = items.Single(i => i.GetProperty("kind").GetString() == "mention");
        Assert.Equal("dana-gh mentioned you: @noa-gh can you check the Brightpath invoices too?", mention.GetProperty("snippet").GetString());
        Assert.All(items, i => Assert.True(i.GetProperty("snippet").GetString()!.Length <= 280));
        // Nothing for the stranger, and nobody but Noa got these.
        var owners = await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.Provider == "github" && s.ThreadId != null && s.ThreadId.StartsWith("halden/billing#")).Select(s => s.UserId).ToListAsync(Ct));
        Assert.Equal([noaId, noaId, noaId], owners);

        // Noa submits her review: the request is done in GitHub, and Kept suggests done.
        await _host.DeliverAsync("pull_request_review", new
        {
            action = "submitted",
            review = new { id = 88001L, body = "Looks good", state = "approved", html_url = pr.Url + "#pullrequestreview-88001", user = GitHubHost.User(me), submitted_at = Now.AddMinutes(-5) },
            pull_request = GitHubHost.IssueObject(pr),
            sender = GitHubHost.User(me),
            repository = repo,
        });
        review = (await _host.IncomingAsync(client)).Single(i => i.GetProperty("kind").GetString() == "reviewRequest");
        Assert.True(review.GetProperty("resolvedInSource").GetBoolean());
        Assert.True(review.GetProperty("suggestDone").GetBoolean());

        // The issue closes as completed (GitHub's default, no reason given): the assignment and the mention on it are done
        // too, and finished work closes Noa's task on it with nothing to confirm (#192).
        var closed = issue with { Closed = true, ClosedAt = Now.AddMinutes(-1), UpdatedAt = Now.AddMinutes(-1) };
        await _host.DeliverAsync("issues", new { action = "closed", issue = GitHubHost.IssueObject(closed), sender = GitHubHost.User(dana), repository = repo });
        items = await _host.IncomingAsync(client);
        Assert.All(items, i => Assert.True(i.GetProperty("resolvedInSource").GetBoolean()));
        assigned = items.Single(i => i.GetProperty("kind").GetString() == "assignedIssue");
        Assert.Equal((false, "done"), (assigned.GetProperty("suggestDone").GetBoolean(), assigned.GetProperty("work").GetProperty("status").GetString()));
    }

    [Fact]
    public async Task A_merged_pull_request_and_an_answered_mention_suggest_done()
    {
        var (client, _, me, _) = await PersonAsync("tom-gh", 1003);
        var oren = GitHub.Person(2002, "oren-gh", "Oren Shalev");
        var repo = GitHubHost.Repo("halden/portal");
        var pr = FakeGitHub.Issue("halden/portal", 77, "Renewal banner", oren, Now.AddMinutes(-40), pr: true, assignees: [me], body: "Ping @tom-gh for the copy");

        // Opened with Tom assigned and mentioned in the description.
        await _host.DeliverAsync("pull_request", new { action = "opened", pull_request = GitHubHost.IssueObject(pr), sender = GitHubHost.User(oren), repository = repo });
        var items = await _host.IncomingAsync(client);
        Assert.Equal(["assignedIssue", "mention"], items.Select(i => i.GetProperty("kind").GetString()).Order().ToArray());

        // Tom answers in the conversation: the mention is answered.
        await _host.DeliverAsync("issue_comment", new
        {
            action = "created",
            issue = new { number = 77, title = "Renewal banner", html_url = pr.Url, state = "open", pull_request = new { url = "x" }, user = GitHubHost.User(oren) },
            comment = new { id = 77101L, html_url = pr.Url + "#issuecomment-77101", body = "Copy is in the doc", user = GitHubHost.User(me), created_at = Now.AddMinutes(-15) },
            sender = GitHubHost.User(me),
            repository = repo,
        });
        Assert.True((await _host.IncomingAsync(client)).Single(i => i.GetProperty("kind").GetString() == "mention").GetProperty("resolvedInSource").GetBoolean());

        // Merged: finished work, so Kept closes Tom's task itself (#192).
        var merged = pr with { Closed = true, MergedAt = Now.AddMinutes(-2), ClosedAt = Now.AddMinutes(-2), UpdatedAt = Now.AddMinutes(-2) };
        await _host.DeliverAsync("pull_request", new { action = "closed", pull_request = GitHubHost.IssueObject(merged), sender = GitHubHost.User(oren), repository = repo });
        var assigned = (await _host.IncomingAsync(client)).Single(i => i.GetProperty("kind").GetString() == "assignedIssue");
        Assert.True(assigned.GetProperty("resolvedInSource").GetBoolean());
        Assert.Equal((false, "done"), (assigned.GetProperty("suggestDone").GetBoolean(), assigned.GetProperty("work").GetProperty("status").GetString()));
    }

    [Fact]
    public async Task A_pull_request_closed_unmerged_or_an_issue_not_planned_only_suggests_done()
    {
        var (client, _, me, _) = await PersonAsync("ido-gh", 1006);
        var oren = GitHub.Person(2005, "oren-unmerged-gh", "Oren Shalev");
        var repo = GitHubHost.Repo("halden/portal");
        var pr = FakeGitHub.Issue("halden/portal", 90, "Try a new banner", oren, Now.AddMinutes(-40), pr: true, assignees: [me]);
        var issue = FakeGitHub.Issue("halden/portal", 91, "Banner on every page", oren, Now.AddMinutes(-40), assignees: [me]);
        await _host.DeliverAsync("pull_request", new { action = "opened", pull_request = GitHubHost.IssueObject(pr), sender = GitHubHost.User(oren), repository = repo });
        await _host.DeliverAsync("issues", new { action = "opened", issue = GitHubHost.IssueObject(issue), sender = GitHubHost.User(oren), repository = repo });

        var at = Now.AddMinutes(-2);
        await _host.DeliverAsync("pull_request", new { action = "closed", pull_request = GitHubHost.IssueObject(pr with { Closed = true, ClosedAt = at, UpdatedAt = at }), sender = GitHubHost.User(oren), repository = repo });
        await _host.DeliverAsync("issues", new { action = "closed", issue = GitHubHost.IssueObject(issue with { Closed = true, ClosedAt = at, UpdatedAt = at, StateReason = "not_planned" }), sender = GitHubHost.User(oren), repository = repo });
        var items = await _host.IncomingAsync(client);
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal((true, true, "open"),
            (i.GetProperty("resolvedInSource").GetBoolean(), i.GetProperty("suggestDone").GetBoolean(), i.GetProperty("work").GetProperty("status").GetString())));
        var hints = await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().Where(s => s.ThreadId == pr.Thread || s.ThreadId == issue.Thread)
            .OrderBy(s => s.ThreadId).Select(s => s.HintsJson).ToListAsync(Ct));
        Assert.Equal(["unmerged", "not_planned"], hints.Select(GitHubConnector.ClosedAsOf));
    }

    [Fact]
    public async Task Polling_finds_the_same_work_without_webhooks_and_sees_it_done_in_github()
    {
        var (client, _, me, connection) = await PersonAsync("sam-gh", 1004);
        var dana = GitHub.Person(2003, "dana-poll-gh", "Dana Levi");
        var issue = GitHub.Add(FakeGitHub.Issue("halden/renewals", 12, "Renewal reminders go out twice", dana, Now.AddHours(-2), assignees: [me]));
        var pr = GitHub.Add(FakeGitHub.Issue("halden/renewals", 13, "Send renewal reminders once", dana, Now.AddHours(-1), pr: true, reviewers: [me]));
        var talk = GitHub.Add(FakeGitHub.Issue("halden/renewals", 14, "Q4 renewal emails", dana, Now.AddHours(-3)));
        GitHub.Comment(talk, dana, "@sam-gh which template do we use?", Now.AddMinutes(-50));

        await _host.SyncAsync(client, connection);
        var items = await _host.IncomingAsync(client);
        Assert.Equal(["assignedIssue", "mention", "reviewRequest"], items.Select(i => i.GetProperty("kind").GetString()).Order().ToArray());
        Assert.Contains(GitHub.Searches, q => q.Contains("user-review-requested:@me", StringComparison.Ordinal));

        // Closed, reviewed (no longer asked) and answered on GitHub: the next sync sees each one done.
        GitHub.Add(issue with { Closed = true, ClosedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-5) });
        GitHub.Add(pr with { RequestedReviewers = [], UpdatedAt = Now.AddMinutes(-4) });
        GitHub.Comment(talk, me, "The new one", Now.AddMinutes(-3));
        factory.Clock.Set(Now.AddMinutes(1));
        await _host.SyncAsync(client, connection);
        items = await _host.IncomingAsync(client);
        Assert.All(items, i => Assert.True(i.GetProperty("resolvedInSource").GetBoolean(), i.GetProperty("kind").GetString()));
        Assert.Equal(3, items.Count);
    }

    [Fact]
    public async Task Every_search_names_issues_or_pulls_and_a_refused_one_skips_only_itself()
    {
        var (client, _, me, connection) = await PersonAsync("lea-gh", 1005);
        var dana = GitHub.Person(2004, "dana-422-gh", "Dana Levi");
        GitHub.Add(FakeGitHub.Issue("halden/renewals", 21, "Renewal letter typo", dana, Now.AddHours(-2), assignees: [me]));
        GitHub.Add(FakeGitHub.Issue("halden/renewals", 22, "Fix the renewal letter", dana, Now.AddHours(-1), pr: true, assignees: [me]));
        var talk = GitHub.Add(FakeGitHub.Issue("halden/renewals", 23, "Q1 letters", dana, Now.AddHours(-3)));
        GitHub.Comment(talk, dana, "@lea-gh can you check these?", Now.AddMinutes(-40));

        // GitHub refuses the mentions search: the sync still succeeds with what the others found.
        GitHub.RefuseSearch = q => q.Contains("mentions:@me", StringComparison.Ordinal);
        var result = await _host.SyncAsync(client, connection);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("error").ValueKind);
        Assert.Equal(["assignedIssue", "assignedIssue"], (await _host.IncomingAsync(client)).Select(i => i.GetProperty("kind").GetString()).ToArray());
        Assert.All(GitHub.Searches, q => Assert.True(q.StartsWith("is:issue ", StringComparison.Ordinal) || q.StartsWith("is:pr ", StringComparison.Ordinal), q));

        // The cursor stayed, so once GitHub takes the search again the mention from before is still found.
        GitHub.RefuseSearch = _ => false;
        factory.Clock.Set(Now.AddMinutes(10));
        await _host.SyncAsync(client, connection);
        Assert.Contains("mention", (await _host.IncomingAsync(client)).Select(i => i.GetProperty("kind").GetString()));
    }
}
