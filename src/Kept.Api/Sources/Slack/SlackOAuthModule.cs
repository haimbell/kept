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

namespace Kept.Api.Sources.Slack;

/// <param name="ReturnTo">Where the callback sends the browser back to; see <see cref="OAuthReturn"/>.</param>
public sealed record SlackStartRequest(bool Consent, string? ReturnTo = null);

/// <summary>
/// Slack OAuth v2 with user-token scopes only, read-only: each person connects their own Slack account in their own
/// browser, and the connection always belongs to whoever started the flow. A Slack account speaks for one Kept
/// person only. Nothing is stored unless every required scope was granted.
/// </summary>
public sealed class SlackOAuthModule : IEndpointModule
{
    public const string CallbackPath = "/api/connections/slack/callback";
    private const string NonceCookie = "kept.slack";
    private const string Purpose = "kept.slack-oauth";

    private sealed record OAuthState(Guid UserId, Guid OrgId, string Nonce, string? ReturnTo = null);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/connections/slack/start", async (SlackStartRequest request, HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            ISlackClient slack, IOptions<SlackOptions> options, IDataProtectionProvider protection) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!options.Value.Enabled) return Results.Conflict(new { error = "slackNotConfigured" });
            if (!request.Consent)
            {
                // The consent screen is not optional: the person agrees to exactly what Kept reads.
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["consent"] = ["Agree to what Kept reads before connecting your Slack."] });
            }

            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var state = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector()
                .Protect(JsonSerializer.Serialize(new OAuthState(me.Id, me.OrgId, nonce, OAuthReturn.Resolve(request.ReturnTo))), TimeSpan.FromMinutes(15));
            // Lax: Slack's redirect back is a top-level navigation from another site, which Strict cookies skip.
            http.Response.Cookies.Append(NonceCookie, nonce, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = CallbackPath,
                MaxAge = TimeSpan.FromMinutes(15),
            });

            // The workspace the org already uses, so the person lands in the right one.
            var team = await db.ExternalIdentities.AsNoTracking().Where(i => i.Provider == SignalProviders.Slack).Select(i => i.ExternalUserId).FirstOrDefaultAsync();
            return Results.Ok(new { url = slack.AuthorizeUrl(state, SlackScopes.All, RedirectUri(http, options.Value), team?.Split(':')[0]) });
        }).RequireAuthorization();

        // Anonymous on purpose: the auth cookie is SameSite=Strict and not sent on Slack's redirect. The signed,
        // time-limited state plus the nonce cookie from the same browser identify who started it.
        app.MapGet(CallbackPath, async (string? code, string? state, string? error, HttpContext http, KeptDbContext db, ICurrentOrg currentOrg,
            ISlackClient slack, IOptions<SlackOptions> options, IDataProtectionProvider protection, ISecretProtector secrets, TimeProvider clock, CancellationToken ct) =>
        {
            OAuthState? s;
            try
            {
                s = state is null ? null : JsonSerializer.Deserialize<OAuthState>(protection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(state));
            }
            catch (CryptographicException)
            {
                s = null;
            }

            var back = s?.ReturnTo;
            var nonce = http.Request.Cookies[NonceCookie];
            http.Response.Cookies.Delete(NonceCookie, new CookieOptions { Path = CallbackPath });
            if (s is null || nonce is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(nonce), Encoding.ASCII.GetBytes(s.Nonce)))
            {
                return Results.Redirect(OAuthReturn.To(back, "slack=invalid"));
            }

            if (error is not null || code is null)
            {
                return Results.Redirect(OAuthReturn.To(back, "slack=denied"));
            }

            using var _ = currentOrg.Use(s.OrgId);
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == s.UserId && u.OrgId == s.OrgId, ct);
            if (user is null) return Results.Redirect(OAuthReturn.To(back, "slack=invalid"));

            SlackToken token;
            SlackIdentity who;
            try
            {
                token = await slack.ExchangeCodeAsync(code, RedirectUri(http, options.Value), ct);
                who = await slack.AuthTestAsync(token.AccessToken, ct);
            }
            catch (Exception e) when (e is SlackAuthException or SlackApiException or HttpRequestException or SlackRateLimitedException)
            {
                return Results.Redirect(OAuthReturn.To(back, "slack=failed"));
            }

            var granted = token.Scope.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var key = SlackCredentials.IdentityKey(who.TeamId, who.UserId);
            var identity = await db.ExternalIdentities.FirstOrDefaultAsync(i => i.Provider == SignalProviders.Slack && i.ExternalUserId == key, ct);
            var refusal = SlackScopes.Required.Any(x => !granted.Contains(x)) ? "scope"
                : identity is not null && identity.UserId != user.Id ? "taken"
                : null;
            if (refusal is not null)
            {
                // Unticked permissions, or a Slack account another person already connected: nothing is kept, the token is revoked.
                try { await slack.RevokeAsync(token.AccessToken, ct); }
                catch (Exception e) when (e is SlackAuthException or SlackApiException or HttpRequestException or SlackRateLimitedException) { }
                return Results.Redirect(OAuthReturn.To(back, $"slack={refusal}"));
            }

            var now = clock.GetUtcNow();
            var connection = await db.Connections.FirstOrDefaultAsync(c => c.Provider == SignalProviders.Slack && c.UserId == user.Id && !c.IsSample, ct);
            var display = $"{who.User} · {who.Team}";
            if (connection is null)
            {
                connection = new Connection
                {
                    Provider = SignalProviders.Slack,
                    Scope = ConnectionScope.User,
                    UserId = user.Id,
                    ConnectedById = user.Id,
                    DisplayName = display,
                    ConnectedAt = now,
                };
                db.Connections.Add(connection);
            }
            else if (connection.CredentialsCiphertext is { } old && SlackCredentials.FromJson(secrets.Unprotect(old)) is { } previous
                     && (previous.TeamId != who.TeamId || previous.UserId != who.UserId))
            {
                // Another Slack account now: start over.
                connection.SyncCursor = null;
                await db.ExternalIdentities.Where(i => i.UserId == user.Id && i.Provider == SignalProviders.Slack).ExecuteDeleteAsync(ct);
                identity = null;
            }

            connection.DisplayName = display.Length <= 200 ? display : display[..200];
            connection.Status = ConnectionStatus.Active;
            connection.CredentialsCiphertext = secrets.Protect(new SlackCredentials(
                token.AccessToken, who.UserId, who.TeamId, who.Team, who.User, who.Url, granted, token.RefreshToken,
                token.ExpiresInSeconds is { } secs ? now.AddSeconds(secs) : null).ToJson());

            if (identity is null)
            {
                db.ExternalIdentities.Add(new ExternalIdentity { UserId = user.Id, Provider = SignalProviders.Slack, ExternalUserId = key, Login = "@" + who.User, Confirmed = true });
            }
            else
            {
                identity.Login = "@" + who.User;
            }

            await ConnectionsModule.Schedule(db, connection.Id, now, ct);
            await db.SaveChangesAsync(ct);
            return Results.Redirect(OAuthReturn.To(back, "connected=slack"));
        }).AllowAnonymous();
    }

    public static string RedirectUri(HttpContext http, SlackOptions options) =>
        options.RedirectUri is { Length: > 0 } configured ? configured : $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{CallbackPath}";
}

/// <summary>Disconnect: <c>auth.revoke</c> so the token stops working, and the Slack identity link goes too.</summary>
public sealed class SlackRevoker(ISlackClient slack, KeptDbContext db) : IConnectionRevoker
{
    public string Provider => SignalProviders.Slack;

    public async Task RevokeAsync(Connection connection, string credentials, CancellationToken ct)
    {
        if (connection.UserId is { } userId)
        {
            await db.ExternalIdentities.Where(i => i.UserId == userId && i.Provider == SignalProviders.Slack).ExecuteDeleteAsync(ct);
        }

        await slack.RevokeAsync(SlackCredentials.FromJson(credentials).AccessToken, ct);
    }
}
