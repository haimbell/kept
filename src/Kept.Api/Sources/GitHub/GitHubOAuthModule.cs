using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.GitHub;

public sealed record GitHubStartRequest(bool Consent);

/// <summary>
/// Each person connects their GitHub identity through the GitHub App's user authorization (OAuth web flow with the
/// App's client id and secret), in their own browser: Kept learns their login and id, to match assignees, reviewers
/// and mentions, and keeps their user token (encrypted) for polling. The token can only read what the App was
/// installed on and the person can see, with the App's read-only permissions. A GitHub account speaks for one Kept
/// person only.
/// </summary>
public sealed class GitHubOAuthModule : IEndpointModule
{
    public const string CallbackPath = "/api/connections/github/callback";
    private const string NonceCookie = "kept.github";
    private const string Purpose = "kept.github-oauth";

    private sealed record OAuthState(Guid UserId, Guid OrgId, string Nonce);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/connections/github/start", async (GitHubStartRequest request, HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            IGitHubClient github, IOptions<GitHubOptions> options, IDataProtectionProvider protection) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!options.Value.Enabled) return Results.Conflict(new { error = "githubNotConfigured" });
            if (!request.Consent)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["consent"] = ["Agree to what Kept reads before connecting your GitHub."] });
            }

            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var state = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector()
                .Protect(JsonSerializer.Serialize(new OAuthState(me.Id, me.OrgId, nonce)), TimeSpan.FromMinutes(15));
            http.Response.Cookies.Append(NonceCookie, nonce, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = CallbackPath,
                MaxAge = TimeSpan.FromMinutes(15),
            });
            return Results.Ok(new { url = github.AuthorizeUrl(options.Value.ClientId!, state, RedirectUri(http, options.Value)) });
        }).RequireAuthorization();

        // Anonymous on purpose: the auth cookie is SameSite=Strict and not sent on GitHub's redirect.
        app.MapGet(CallbackPath, async (string? code, string? state, string? error, HttpContext http, KeptDbContext db, ICurrentOrg currentOrg,
            IGitHubClient github, IServiceProvider services, IDataProtectionProvider protection, ISecretProtector secrets, TimeProvider clock, CancellationToken ct) =>
        {
            OAuthState? s;
            try
            {
                s = state is null ? null : JsonSerializer.Deserialize<OAuthState>(protection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(state));
            }
            catch (Exception e) when (e is CryptographicException or JsonException)
            {
                s = null;
            }

            var nonce = http.Request.Cookies[NonceCookie];
            http.Response.Cookies.Delete(NonceCookie, new CookieOptions { Path = CallbackPath });
            if (s is null || nonce is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(nonce), Encoding.ASCII.GetBytes(s.Nonce)))
            {
                return Results.Redirect("/settings/connections?github=invalid");
            }

            if (error is not null || code is null) return Results.Redirect("/settings/connections?github=denied");

            using var _ = currentOrg.Use(s.OrgId);
            // Read after the org is in scope: the App is the one this org saved.
            var options = services.GetRequiredService<IOptions<GitHubOptions>>().Value;
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == s.UserId && u.OrgId == s.OrgId, ct);
            if (user is null || !options.Enabled) return Results.Redirect("/settings/connections?github=invalid");
            var appCreds = new GitHubAppCredentials(options.ClientId!, options.ClientSecret!);

            GitHubToken token;
            GitHubUser who;
            try
            {
                token = await github.ExchangeCodeAsync(appCreds, code, RedirectUri(http, options), ct);
                who = await github.MeAsync(token.AccessToken, ct);
            }
            catch (Exception e) when (e is GitHubAuthException or GitHubApiException or HttpRequestException or GitHubRateLimitedException or JsonException)
            {
                return Results.Redirect("/settings/connections?github=failed");
            }

            var key = who.Id.ToString(CultureInfo.InvariantCulture);
            var identity = await db.ExternalIdentities.FirstOrDefaultAsync(i => i.Provider == SignalProviders.GitHub && i.ExternalUserId == key, ct);
            if (identity is not null && identity.UserId != user.Id)
            {
                // A GitHub account another person already connected: nothing is kept, the grant is revoked.
                try { await github.RevokeAsync(appCreds, token.AccessToken, ct); }
                catch (Exception e) when (e is GitHubAuthException or GitHubApiException or HttpRequestException or GitHubRateLimitedException) { }
                return Results.Redirect("/settings/connections?github=taken");
            }

            var now = clock.GetUtcNow();
            var connection = await db.Connections.FirstOrDefaultAsync(c => c.Provider == SignalProviders.GitHub && c.UserId == user.Id && !c.IsSample, ct);
            if (connection is null)
            {
                connection = new Connection
                {
                    Provider = SignalProviders.GitHub,
                    Scope = ConnectionScope.User,
                    UserId = user.Id,
                    ConnectedById = user.Id,
                    DisplayName = who.Login,
                    ConnectedAt = now,
                };
                db.Connections.Add(connection);
            }
            else if (connection.CredentialsCiphertext is { } old && GitHubCredentials.FromJson(secrets.Unprotect(old)).UserId != who.Id)
            {
                // Another GitHub account now: start over.
                connection.SyncCursor = null;
                await db.ExternalIdentities.Where(i => i.UserId == user.Id && i.Provider == SignalProviders.GitHub).ExecuteDeleteAsync(ct);
                identity = null;
            }

            var display = who.Name is { Length: > 0 } name && name != who.Login ? $"{who.Login} · {name}" : who.Login;
            connection.DisplayName = display.Length <= 200 ? display : display[..200];
            connection.Status = ConnectionStatus.Active;
            connection.CredentialsCiphertext = secrets.Protect(GitHubCredentials.From(who, token, now).ToJson());

            if (identity is null)
            {
                db.ExternalIdentities.Add(new ExternalIdentity { UserId = user.Id, Provider = SignalProviders.GitHub, ExternalUserId = key, Login = who.Login, Confirmed = true });
            }
            else
            {
                identity.Login = who.Login;
            }

            await ConnectionsModule.Schedule(db, connection.Id, now, ct);
            await db.SaveChangesAsync(ct);
            return Results.Redirect("/settings/connections?connected=github");
        }).AllowAnonymous();
    }

    /// <summary>Where GitHub and browsers reach Kept: GitHub__PublicUrl, else what Kept sees on the request.</summary>
    public static string PublicBase(HttpContext http, GitHubOptions options) =>
        options.PublicUrl is { Length: > 0 } configured ? configured.TrimEnd('/') : $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";

    public static string RedirectUri(HttpContext http, GitHubOptions options) =>
        options.RedirectUri is { Length: > 0 } configured ? configured : PublicBase(http, options) + CallbackPath;
}

/// <summary>Disconnect: the person's authorization of the App is revoked on GitHub, and the GitHub identity link goes too.</summary>
public sealed class GitHubRevoker(IGitHubClient github, KeptDbContext db, IOptions<GitHubOptions> options) : IConnectionRevoker
{
    public string Provider => SignalProviders.GitHub;

    public async Task RevokeAsync(Connection connection, string credentials, CancellationToken ct)
    {
        if (connection.UserId is { } userId)
        {
            await db.ExternalIdentities.Where(i => i.UserId == userId && i.Provider == SignalProviders.GitHub).ExecuteDeleteAsync(ct);
        }

        if (options.Value.Enabled)
        {
            await github.RevokeAsync(new GitHubAppCredentials(options.Value.ClientId!, options.Value.ClientSecret!), GitHubCredentials.FromJson(credentials).AccessToken, ct);
        }
    }
}
