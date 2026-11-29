using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Api.Sources.Google;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources;

/// <summary>calendar: the person's Google Calendar. gmail: their own mailbox, after consent. sharedInbox: an org mailbox (admin).</summary>
/// <param name="ReturnTo">Where the callback sends the browser back to; see <see cref="OAuthReturn"/>.</param>
/// <param name="Account">Reconnect this account: Google's sign-in starts on it.</param>
/// <param name="Another">Add another account (work and personal): Google's sign-in starts on its account chooser, not on the Kept email.</param>
public sealed record GoogleStartRequest(string? Product, bool Consent, string? ReturnTo = null, string? Account = null, bool Another = false);

/// <summary>
/// Google OAuth, read-only and incremental: each person connects their own calendar and, after the consent screen,
/// their own mailbox. Nobody can connect a mailbox for someone else: the connection always belongs to whoever started
/// the flow in their own browser. An admin connects shared inboxes (support@) for the org.
/// A person may connect several Google accounts (work and personal): connections are matched by the account Google
/// signed in, so the same account again is a reconnect (its tokens are replaced) and a different one is a new
/// connection beside it. A new one is labelled Work or Personal from its address, and a personal one starts Private.
/// </summary>
public sealed class GoogleOAuthModule : IEndpointModule
{
    public const string CallbackPath = "/api/connections/google/callback";
    private const string NonceCookie = "kept.google";
    private const string Purpose = "kept.google-oauth";

    private sealed record OAuthState(Guid UserId, Guid OrgId, string Product, string Nonce, string? ReturnTo = null);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/connections/google/start", async (GoogleStartRequest request, HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            IGoogleClient google, IOptions<GoogleOptions> options, IDataProtectionProvider protection) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!options.Value.Enabled) return Results.Conflict(new { error = "googleNotConfigured" });
            var product = request.Product;
            if (product is not ("calendar" or "gmail" or "sharedInbox"))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["product"] = ["Use calendar, gmail or sharedInbox."] });
            }

            if (product == "gmail" && !request.Consent)
            {
                // The consent screen is not optional: the person must agree to exactly what Kept reads.
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["consent"] = ["Agree to what Kept reads before connecting your mailbox."] });
            }

            if (product == "sharedInbox" && !me.IsAdmin) return Results.Forbid();

            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var state = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector()
                .Protect(JsonSerializer.Serialize(new OAuthState(me.Id, me.OrgId, product, nonce, OAuthReturn.Resolve(request.ReturnTo))), TimeSpan.FromMinutes(15));
            // Lax: Google's redirect back is a top-level navigation from another site, which Strict cookies skip.
            http.Response.Cookies.Append(NonceCookie, nonce, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = CallbackPath,
                MaxAge = TimeSpan.FromMinutes(15),
            });

            // Google's sign-in starts on the account being reconnected, else the Kept email; "Add another" shows the chooser.
            var email = await db.Users.Where(u => u.Id == me.Id).Select(u => u.Email).SingleAsync();
            var hint = product == "sharedInbox" || request.Another ? null : request.Account is { Length: > 0 and <= 320 } account ? account.Trim() : email;
            var url = google.AuthorizeUrl(state, Scopes(product), RedirectUri(http, options.Value), hint);
            return Results.Ok(new { url });
        }).RequireAuthorization();

        // Anonymous on purpose: the auth cookie is SameSite=Strict and not sent on Google's redirect. The signed,
        // time-limited state plus the nonce cookie from the same browser identify who started it.
        app.MapGet(CallbackPath, async (string? code, string? state, string? error, HttpContext http, KeptDbContext db, ICurrentOrg currentOrg,
            IGoogleClient google, IOptions<GoogleOptions> options, IDataProtectionProvider protection, ISecretProtector secrets, TimeProvider clock, CancellationToken ct) =>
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
            if (s is null || nonce is null || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(nonce), System.Text.Encoding.ASCII.GetBytes(s.Nonce)))
            {
                return Results.Redirect(OAuthReturn.To(back, "google=invalid"));
            }

            if (error is not null || code is null)
            {
                return Results.Redirect(OAuthReturn.To(back, "google=denied"));
            }

            using var _ = currentOrg.Use(s.OrgId);
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == s.UserId && u.OrgId == s.OrgId, ct);
            if (user is null) return Results.Redirect(OAuthReturn.To(back, "google=invalid"));

            GoogleToken token;
            string account;
            try
            {
                token = await google.ExchangeCodeAsync(code, RedirectUri(http, options.Value), ct);
                account = (await google.AccountEmailAsync(token.AccessToken, ct)).ToLowerInvariant();
            }
            catch (Exception e) when (e is GoogleAuthException or HttpRequestException)
            {
                return Results.Redirect(OAuthReturn.To(back, "google=failed"));
            }

            var granted = token.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var needed = s.Product == "calendar" ? GoogleScopes.CalendarEvents : GoogleScopes.GmailRead;
            if (!granted.Contains(needed))
            {
                // The person unticked the permission on Google's screen: nothing is stored.
                return Results.Redirect(OAuthReturn.To(back, "google=scope"));
            }

            var provider = s.Product switch { "calendar" => Providers.GoogleCalendar, "gmail" => Providers.Gmail, _ => Providers.SharedGmail };
            var shared = provider == Providers.SharedGmail;
            var connection = shared
                ? await db.Connections.FirstOrDefaultAsync(c => c.Provider == provider && c.Scope == ConnectionScope.Org && c.DisplayName == account, ct)
                // The same account is a reconnect; another account of the same person is a connection of its own. A sample source never is.
                : await db.Connections.FirstOrDefaultAsync(c => c.Provider == provider && c.UserId == user.Id && c.DisplayName == account && !c.IsSample, ct);
            var previous = connection?.CredentialsCiphertext is { } cipher ? GoogleCredentials.FromJson(secrets.Unprotect(cipher)) : null;
            var refresh = token.RefreshToken ?? previous?.RefreshToken;
            if (refresh is null) return Results.Redirect(OAuthReturn.To(back, "google=failed"));

            var now = clock.GetUtcNow();
            if (connection is null)
            {
                connection = new Connection
                {
                    Provider = provider,
                    Scope = shared ? ConnectionScope.Org : ConnectionScope.User,
                    UserId = shared ? null : user.Id,
                    ConnectedById = user.Id,
                    DisplayName = account,
                    ConnectedAt = now,
                };
                if (!shared)
                {
                    // The same account's other connection (its calendar, its mailbox) already says what it is.
                    var sibling = await db.Connections.AsNoTracking()
                        .Where(c => c.UserId == user.Id && c.DisplayName == account && (c.Provider == Providers.Gmail || c.Provider == Providers.GoogleCalendar))
                        .Select(c => new { c.Label, c.Private }).FirstOrDefaultAsync(ct);
                    connection.Label = sibling?.Label ?? AccountLabels.Guess(account);
                    connection.Private = sibling?.Private ?? AccountLabels.IsPersonalDomain(account);
                }

                db.Connections.Add(connection);
            }

            connection.DisplayName = account;
            connection.Status = ConnectionStatus.Active;
            connection.CredentialsCiphertext = secrets.Protect(new GoogleCredentials(account, refresh, token.AccessToken, now.AddSeconds(token.ExpiresInSeconds), granted).ToJson());
            await ConnectionsModule.Schedule(db, connection.Id, now, ct);
            await db.SaveChangesAsync(ct);
            return Results.Redirect(OAuthReturn.To(back, $"connected={s.Product}"));
        }).AllowAnonymous();
    }

    public static IReadOnlyCollection<string> Scopes(string product) => product == "calendar"
        ? [GoogleScopes.OpenId, GoogleScopes.Email, GoogleScopes.CalendarEvents]
        : [GoogleScopes.OpenId, GoogleScopes.Email, GoogleScopes.GmailRead];

    public static string RedirectUri(HttpContext http, GoogleOptions options) =>
        options.RedirectUri is { Length: > 0 } configured ? configured : $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{CallbackPath}";
}
