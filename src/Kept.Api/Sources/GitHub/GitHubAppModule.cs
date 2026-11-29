using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Api.Sources.ConnectorApps;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The GitHub App in one click, through GitHub's App Manifest flow:
/// <list type="number">
/// <item><c>GET /api/connector-apps/github/manifest/start?org=</c> (admins): a page that posts Kept's manifest to
/// GitHub (the admin's account, or a GitHub organisation), with a state bound to this admin and this browser.</item>
/// <item>GitHub creates the App and sends the admin back to <c>…/manifest/callback?code&amp;state</c>: Kept verifies the
/// state, converts the code into the App's id, slug, client id and secret, webhook secret and private key, stores them
/// encrypted like every connector app secret, and sends the admin on to install the App and pick repositories.</item>
/// <item>After the install GitHub calls <c>…/setup?installation_id</c>: Kept reads that installation with the App JWT
/// (no public URL needed) and opens Settings → Connections.</item>
/// </list>
/// Plus <c>GET …/installations</c> and <c>POST …/installations/refresh</c> for where the App is installed.
/// </summary>
public sealed class GitHubAppModule : IEndpointModule
{
    public const string StartPath = "/api/connector-apps/github/manifest/start";
    public const string ManifestCallbackPath = "/api/connector-apps/github/manifest/callback";
    public const string SetupPath = "/api/connector-apps/github/setup";
    public const string InstallationsPath = "/api/connector-apps/github/installations";
    private const string NonceCookie = "kept.github-app";
    private const string Purpose = "kept.github-manifest";

    private sealed record ManifestState(Guid UserId, Guid OrgId, string Nonce);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(StartPath, async (string? org, HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            IOptions<GitHubOptions> options, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            if (!GitHubManifest.ValidOrg(org))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["org"] = ["A GitHub organisation login is letters, digits and hyphens."] });
            }

            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var state = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector()
                .Protect(JsonSerializer.Serialize(new ManifestState(me.Id, me.OrgId, nonce)), TimeSpan.FromMinutes(30));
            // Lax: GitHub's redirect back is a top-level navigation from another site, which Strict cookies skip.
            http.Response.Cookies.Append(NonceCookie, nonce, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = ManifestCallbackPath,
                MaxAge = TimeSpan.FromMinutes(30),
            });

            var orgName = await db.Organisations.Where(o => o.Id == me.OrgId).Select(o => o.Name).SingleAsync(ct);
            var manifest = GitHubManifest.Build(orgName, GitHubOAuthModule.PublicBase(http, options.Value));
            var scriptNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            http.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; style-src 'unsafe-inline'; script-src 'nonce-{scriptNonce}'; form-action https://github.com; base-uri 'none'; frame-ancestors 'none'";
            http.Response.Headers.CacheControl = "no-store";
            return Results.Content(GitHubManifest.AutoSubmitPage(GitHubManifest.NewAppUrl(org, state), manifest, scriptNonce), "text/html; charset=utf-8");
        }).RequireAuthorization();

        // Anonymous on purpose: the auth cookie is SameSite=Strict and not sent on GitHub's redirect. The signed,
        // time-limited state plus the nonce cookie from the same browser identify the admin who started it.
        app.MapGet(ManifestCallbackPath, async (string? code, string? state, HttpContext http, KeptDbContext db, ICurrentOrg currentOrg, UserManager<KeptUser> users,
            IGitHubClient github, ConnectorAppStore store, IDataProtectionProvider protection, ISecretProtector secrets, TimeProvider clock,
            ILogger<GitHubAppModule> log, CancellationToken ct) =>
        {
            ManifestState? s;
            try
            {
                s = state is null ? null : JsonSerializer.Deserialize<ManifestState>(protection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(state));
            }
            catch (Exception e) when (e is CryptographicException or JsonException)
            {
                s = null;
            }

            var nonce = http.Request.Cookies[NonceCookie];
            http.Response.Cookies.Delete(NonceCookie, new CookieOptions { Path = ManifestCallbackPath });
            if (s is null || nonce is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(nonce), Encoding.ASCII.GetBytes(s.Nonce)))
            {
                return Results.Redirect("/settings/connections?github-app=invalid");
            }

            if (string.IsNullOrWhiteSpace(code) || code.Length > 200) return Results.Redirect("/settings/connections?github-app=denied");

            using var _ = currentOrg.Use(s.OrgId);
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == s.UserId && u.OrgId == s.OrgId, ct);
            if (user is null || !await users.IsInRoleAsync(user, Roles.Admin)) return Results.Redirect("/settings/connections?github-app=invalid");

            GitHubAppRegistration registration;
            try
            {
                registration = await github.ConvertManifestAsync(code, ct);
            }
            catch (Exception e) when (e is GitHubApiException or GitHubAuthException or HttpRequestException or GitHubRateLimitedException or JsonException)
            {
                log.LogWarning(e, "GitHub App manifest conversion failed");
                return Results.Redirect("/settings/connections?github-app=failed");
            }

            var row = await db.ConnectorApps.FirstOrDefaultAsync(a => a.Key == ConnectorAppDefinition.GitHub.Key, ct);
            if (row is null)
            {
                row = new ConnectorAppCredentials { OrgId = s.OrgId, Key = ConnectorAppDefinition.GitHub.Key };
                db.ConnectorApps.Add(row);
            }
            else if (row.AppId != registration.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                // A new App: the old one's installations are not this one's.
                await db.GitHubInstallations.ExecuteDeleteAsync(ct);
            }

            row.AppId = registration.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row.Slug = registration.Slug.Length <= 100 ? registration.Slug : registration.Slug[..100];
            row.ClientId = registration.ClientId;
            row.ClientSecretCiphertext = secrets.Protect(registration.ClientSecret);
            row.SigningSecretCiphertext = registration.WebhookSecret is { Length: > 0 } hook ? secrets.Protect(hook) : null;
            row.PrivateKeyCiphertext = secrets.Protect(registration.Pem);
            row.UpdatedAt = clock.GetUtcNow();
            row.UpdatedById = user.Id;
            await db.SaveChangesAsync(ct);
            store.Forget();

            // Straight on to installing it, so the admin picks the repositories now.
            return Results.Redirect($"https://github.com/apps/{Uri.EscapeDataString(row.Slug)}/installations/new");
        }).AllowAnonymous();

        // GitHub's "Setup URL" after an install or a change of repositories. Anonymous (cross-site redirect): it only
        // reads, with the App's own JWT, the installation GitHub names, and only an App Kept holds can read it.
        app.MapGet(SetupPath, async (string? installation_id, IServiceScopeFactory scopes, ConnectorAppStore store, ILogger<GitHubAppModule> log, CancellationToken ct) =>
        {
            if (long.TryParse(installation_id, out var id) && id > 0)
            {
                foreach (var org in (await store.GitHubOrgsAsync(ct)).Take(20))
                {
                    await using var scope = scopes.CreateAsyncScope();
                    using var __ = scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(org);
                    try
                    {
                        var options = scope.ServiceProvider.GetRequiredService<IOptions<GitHubOptions>>().Value;
                        if (await scope.ServiceProvider.GetRequiredService<GitHubInstallations>().RefreshOneAsync(options, id, ct)) break;
                    }
                    catch (Exception e) when (e is GitHubApiException or GitHubAuthException or HttpRequestException or GitHubRateLimitedException or JsonException)
                    {
                        log.LogInformation(e, "GitHub installation {Installation} not read for org {Org}", id, org);
                    }
                }
            }

            return Results.Redirect("/settings/connections?connected=github-app");
        }).AllowAnonymous();

        app.MapGet(InstallationsPath, async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, GitHubInstallations installations,
            IOptions<GitHubOptions> options, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            return Results.Ok(View(await installations.CoverageAsync(ct), options.Value));
        }).RequireAuthorization();

        app.MapPost(InstallationsPath + "/refresh", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, GitHubInstallations installations,
            IOptions<GitHubOptions> options, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            if (!options.Value.CanSignJwt) return Results.Conflict(new { error = "githubAppNotConfigured" });
            try
            {
                return Results.Ok(View(await installations.RefreshAsync(options.Value, ct), options.Value));
            }
            catch (Exception e) when (e is GitHubApiException or GitHubAuthException or HttpRequestException or GitHubRateLimitedException)
            {
                return Results.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        }).RequireAuthorization();
    }

    private static object View(GitHubCoverage coverage, GitHubOptions options) => new
    {
        summary = new Localized(coverage.Summary, coverage.SummaryHe),
        accounts = coverage.Accounts,
        repositories = coverage.Repositories,
        allRepositories = coverage.AllRepositories,
        installations = coverage.Installations,
        installUrl = options.InstallUrl,
    };
}
