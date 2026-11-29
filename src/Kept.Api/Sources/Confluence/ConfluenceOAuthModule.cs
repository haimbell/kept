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

namespace Kept.Api.Sources.Confluence;

/// <param name="Consent">The person agreed to what Kept reads (tasks assigned to them, mentions, comments addressed to them).</param>
/// <param name="Site">Optional: the site's address or host ("acme.atlassian.net") when the account has several.</param>
/// <param name="ReturnTo">Where the callback sends the browser back to; see <see cref="OAuthReturn"/>.</param>
public sealed record ConfluenceStartRequest(bool Consent, string? Site, string? ReturnTo = null);

public sealed record ConfluenceSiteRequest(string? SiteId);

public sealed record ConfluenceSiteDto(string Id, string Name, string Url);

/// <summary>The person's own Confluence connection; the sites are those their grant covers (to pick one when there are several).</summary>
public sealed record ConfluenceConnectionDto(Guid Id, ConnectionStatus Status, string DisplayName, ConfluenceSiteDto? Site, IReadOnlyList<ConfluenceSiteDto> Sites, DateTimeOffset? LastSyncedAt);

public sealed record ConfluenceStatusDto(bool Configured, ConfluenceConnectionDto? Connection);

/// <summary>
/// Atlassian OAuth 2.0 (3LO), read-only granular scopes plus offline_access: each person connects their own account.
/// The connection always belongs to whoever started the flow in their own browser. When the grant covers several
/// Confluence sites the person picks one (<c>PUT /api/connections/confluence/site</c>) before anything is read.
/// Disconnect is the generic <c>DELETE /api/connections/{id}</c>: the tokens are deleted and syncing stops.
/// </summary>
public sealed class ConfluenceOAuthModule : IEndpointModule
{
    public const string CallbackPath = "/api/connections/confluence/callback";
    private const string NonceCookie = "kept.confluence";
    private const string Purpose = "kept.confluence-oauth";

    private sealed record OAuthState(Guid UserId, Guid OrgId, string? Site, string Nonce, string? ReturnTo = null);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/connections/confluence", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector secrets,
            IOptions<AtlassianOptions> options, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var connection = await MineAsync(db, me.Id, ct);
            return Results.Ok(new ConfluenceStatusDto(options.Value.Enabled, connection is null ? null : Dto(connection, secrets)));
        }).RequireAuthorization();

        app.MapPost("/api/connections/confluence/start", async (ConfluenceStartRequest request, HttpContext http, ClaimsPrincipal p, UserManager<KeptUser> users,
            KeptDbContext db, IConfluenceClient atlassian, IOptions<AtlassianOptions> options, IDataProtectionProvider protection) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!options.Value.Enabled) return Results.Conflict(new { error = "atlassianNotConfigured" });
            if (!request.Consent)
            {
                // The consent screen is not optional: the person must agree to exactly what Kept reads.
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["consent"] = ["Agree to what Kept reads before connecting Confluence."] });
            }

            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var state = protection.CreateProtector(Purpose).ToTimeLimitedDataProtector()
                .Protect(JsonSerializer.Serialize(new OAuthState(me.Id, me.OrgId, request.Site?.Trim(), nonce, OAuthReturn.Resolve(request.ReturnTo))), TimeSpan.FromMinutes(15));
            // Lax: Atlassian's redirect back is a top-level navigation from another site, which Strict cookies skip.
            http.Response.Cookies.Append(NonceCookie, nonce, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = CallbackPath,
                MaxAge = TimeSpan.FromMinutes(15),
            });
            return Results.Ok(new { url = atlassian.AuthorizeUrl(state, AtlassianScopes.All, RedirectUri(http, options.Value)) });
        }).RequireAuthorization();

        // Anonymous on purpose: the auth cookie is SameSite=Strict and not sent on Atlassian's redirect. The signed,
        // time-limited state plus the nonce cookie from the same browser identify who started it.
        app.MapGet(CallbackPath, async (string? code, string? state, string? error, HttpContext http, KeptDbContext db, ICurrentOrg currentOrg,
            IConfluenceClient atlassian, IOptions<AtlassianOptions> options, IDataProtectionProvider protection, ISecretProtector secrets, TimeProvider clock, CancellationToken ct) =>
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
                return Results.Redirect(OAuthReturn.To(back, "confluence=invalid"));
            }

            if (error is not null || code is null) return Results.Redirect(OAuthReturn.To(back, "confluence=denied"));

            using var _ = currentOrg.Use(s.OrgId);
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == s.UserId && u.OrgId == s.OrgId, ct);
            if (user is null) return Results.Redirect(OAuthReturn.To(back, "confluence=invalid"));

            AtlassianToken token;
            AtlassianAccount account;
            IReadOnlyList<AtlassianSite> sites;
            try
            {
                token = await atlassian.ExchangeCodeAsync(code, RedirectUri(http, options.Value), ct);
                account = await atlassian.MeAsync(token.AccessToken, ct);
                sites = [.. (await atlassian.AccessibleResourcesAsync(token.AccessToken, ct)).Where(x => x.HasConfluence)];
            }
            catch (Exception e) when (e is AtlassianAuthException or AtlassianRateLimitedException or HttpRequestException)
            {
                return Results.Redirect(OAuthReturn.To(back, "confluence=failed"));
            }

            var granted = token.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (AtlassianScopes.Required.Any(x => !granted.Contains(x)))
            {
                // A permission was left out on Atlassian's screen: nothing is stored.
                return Results.Redirect(OAuthReturn.To(back, "confluence=scope"));
            }

            if (sites.Count == 0) return Results.Redirect(OAuthReturn.To(back, "confluence=noSite"));

            var connection = await db.Connections.FirstOrDefaultAsync(c => c.Provider == SignalProviders.Confluence && c.Scope == ConnectionScope.User && c.UserId == user.Id, ct);
            var previous = connection?.CredentialsCiphertext is { } cipher ? ConfluenceCredentials.FromJson(secrets.Unprotect(cipher)) : null;
            var refresh = token.RefreshToken ?? (previous?.AccountId == account.AccountId ? previous.RefreshToken : null);
            if (refresh is null) return Results.Redirect(OAuthReturn.To(back, "confluence=failed"));

            var site = PickSite(sites, s.Site) ?? (sites.Count == 1 ? sites[0] : null)
                       ?? (previous?.AccountId == account.AccountId ? sites.FirstOrDefault(x => x.Id == previous.SiteId) : null);
            var now = clock.GetUtcNow();
            var creds = new ConfluenceCredentials(account.AccountId, account.Email, account.Name, refresh, token.AccessToken, now.AddSeconds(token.ExpiresInSeconds), granted, sites, site?.Id);

            if (connection is null)
            {
                connection = new Connection
                {
                    Provider = SignalProviders.Confluence,
                    Scope = ConnectionScope.User,
                    UserId = user.Id,
                    ConnectedById = user.Id,
                    DisplayName = creds.DisplayName,
                    ConnectedAt = now,
                };
                db.Connections.Add(connection);
            }

            if (previous is not null && (previous.AccountId != account.AccountId || previous.SiteId != site?.Id))
            {
                connection.SyncCursor = null; // Another account or site: start over from the lookback window.
            }

            connection.DisplayName = creds.DisplayName;
            connection.CredentialsCiphertext = secrets.Protect(creds.ToJson());
            if (site is null)
            {
                // Several sites: nothing is read until the person picks one.
                connection.Status = ConnectionStatus.NeedsAttention;
                await db.SaveChangesAsync(ct);
                return Results.Redirect(OAuthReturn.To(back, "confluence=pickSite"));
            }

            connection.Status = ConnectionStatus.Active;
            await ConnectionsModule.Schedule(db, connection.Id, now, ct);
            await db.SaveChangesAsync(ct);
            return Results.Redirect(OAuthReturn.To(back, $"connected={SignalProviders.Confluence}"));
        }).AllowAnonymous();

        app.MapPut("/api/connections/confluence/site", async (ConfluenceSiteRequest request, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            ISecretProtector secrets, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var connection = await MineAsync(db, me.Id, ct);
            if (connection?.CredentialsCiphertext is not { } cipher) return Results.NotFound();
            var creds = ConfluenceCredentials.FromJson(secrets.Unprotect(cipher));
            if (creds.Sites.FirstOrDefault(x => x.Id == request.SiteId) is not { } site)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["siteId"] = ["Pick one of the sites your Atlassian account can open."] });
            }

            if (creds.SiteId != site.Id) connection.SyncCursor = null;
            creds = creds with { SiteId = site.Id, TimeZone = null };
            connection.CredentialsCiphertext = secrets.Protect(creds.ToJson());
            connection.DisplayName = creds.DisplayName;
            connection.Status = ConnectionStatus.Active;
            await ConnectionsModule.Schedule(db, connection.Id, clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(connection, secrets));
        }).RequireAuthorization();
    }

    public static string RedirectUri(HttpContext http, AtlassianOptions options) =>
        options.RedirectUri is { Length: > 0 } configured ? configured : $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{CallbackPath}";

    /// <summary>The site the person named at start: its cloud id, address or host.</summary>
    public static AtlassianSite? PickSite(IReadOnlyList<AtlassianSite> sites, string? wanted)
    {
        if (string.IsNullOrWhiteSpace(wanted)) return null;
        var w = wanted.Trim().TrimEnd('/');
        var host = Uri.TryCreate(w.Contains("://", StringComparison.Ordinal) ? w : "https://" + w, UriKind.Absolute, out var u) ? u.Host : w;
        return sites.FirstOrDefault(x => x.Id == w)
               ?? sites.FirstOrDefault(x => Uri.TryCreate(x.Url, UriKind.Absolute, out var su) && string.Equals(su.Host, host, StringComparison.OrdinalIgnoreCase));
    }

    private static Task<Connection?> MineAsync(KeptDbContext db, Guid userId, CancellationToken ct) =>
        db.Connections.FirstOrDefaultAsync(c => c.Provider == SignalProviders.Confluence && c.Scope == ConnectionScope.User && c.UserId == userId && c.Status != ConnectionStatus.Disconnected, ct);

    private static ConfluenceConnectionDto Dto(Connection c, ISecretProtector secrets)
    {
        var creds = c.CredentialsCiphertext is { } cipher ? ConfluenceCredentials.FromJson(secrets.Unprotect(cipher)) : null;
        static ConfluenceSiteDto Site(AtlassianSite s) => new(s.Id, s.Name, s.Url);
        return new ConfluenceConnectionDto(c.Id, c.Status, c.DisplayName, creds?.Site is { } site ? Site(site) : null, creds is null ? [] : [.. creds.Sites.Select(Site)], c.LastSyncedAt);
    }
}
