using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Core.Access;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Mcp;

/// <summary>Who a valid token acts for, with the scopes it carries and the client it came through.</summary>
public sealed record TokenGrant(Guid UserId, Guid OrgId, IReadOnlyList<string> Scopes, Guid ClientId, string ClientName, bool Personal);

/// <summary>A dynamically registered OAuth client. Registration is stateless: the client id is this, protected.</summary>
public sealed record ClientRegistration(string Id, string Name, IReadOnlyList<string> RedirectUris);

/// <summary>An authorization code's contents (protected, five minutes, single use).</summary>
public sealed record AuthorizationCode(string Nonce, Guid GrantId, Guid UserId, Guid OrgId, string RegistrationId, string RedirectUri, string Challenge);

/// <summary>
/// Kept's tokens for MCP. Personal access tokens are random and stored only as a SHA-256 hash. OAuth access tokens are
/// short-lived Data Protection payloads naming their grant (an <see cref="McpClient"/> row), checked against it on every
/// call so revoking the client cuts them off at once. Refresh tokens are random, hashed on the grant and rotated on use.
/// </summary>
public sealed class McpTokens(KeptDbContext db, IDataProtectionProvider protection, TimeProvider clock)
{
    public const string PatPrefix = "kept_pat_";
    public const string AccessPrefix = "kept_at_";
    public const string RefreshPrefix = "kept_rt_";
    public const string ClientPrefix = "kept_client_";
    public const string CodePrefix = "kept_code_";
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromHours(1);
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private ITimeLimitedDataProtector Protector(string purpose) => protection.CreateProtector("Kept.Mcp", purpose).ToTimeLimitedDataProtector();

    public static string Random(string prefix) => prefix + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public string Protect<T>(string prefix, string purpose, T payload, TimeSpan? lifetime = null)
    {
        var text = JsonSerializer.Serialize(payload, Json);
        var protector = Protector(purpose);
        // Data Protection checks expiry against the system clock, so expiry is set on it too.
        return prefix + (lifetime is { } l ? protector.Protect(text, DateTimeOffset.UtcNow + l) : protector.Protect(text, DateTimeOffset.MaxValue));
    }

    public T? Unprotect<T>(string prefix, string purpose, string? token) where T : class
    {
        if (token is null || !token.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var text = Protector(purpose).Unprotect(token[prefix.Length..], out _);
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record AccessPayload(Guid G, Guid U, Guid O);

    public string IssueAccessToken(McpClient grant) =>
        Protect(AccessPrefix, "access", new AccessPayload(grant.Id, grant.UserId!.Value, grant.OrgId), AccessLifetime);

    /// <summary>Checks a bearer token of either kind. Runs before any org is known, so it reads across orgs by explicit id and org.</summary>
    public async Task<TokenGrant?> ValidateAsync(string token, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (token.StartsWith(PatPrefix, StringComparison.Ordinal))
        {
            var hash = Hash(token);
            var pat = await db.PersonalAccessTokens.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
                .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
            if (pat is null || pat.RevokedAt is not null || (pat.ExpiresAt is { } e && e <= now)
                || !await db.Users.AnyAsync(u => u.Id == pat.UserId && u.OrgId == pat.OrgId, ct))
            {
                return null;
            }

            var since = now.AddMinutes(-1);
            await db.PersonalAccessTokens.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                .Where(t => t.Id == pat.Id && (t.LastUsedAt == null || t.LastUsedAt < since))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, now), ct);
            return new TokenGrant(pat.UserId, pat.OrgId, pat.Scopes, pat.Id, pat.Name, Personal: true);
        }

        if (Unprotect<AccessPayload>(AccessPrefix, "access", token) is { } access)
        {
            var grant = await db.McpClients.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == access.G && c.OrgId == access.O && c.UserId == access.U && c.RevokedAt == null, ct);
            if (grant is null || !await db.Users.AnyAsync(u => u.Id == access.U && u.OrgId == access.O, ct))
            {
                return null;
            }

            var since = now.AddMinutes(-1);
            await db.McpClients.IgnoreQueryFilters([KeptDbContext.OrgFilter])
                .Where(c => c.Id == grant.Id && (c.LastUsedAt == null || c.LastUsedAt < since))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, now), ct);
            return new TokenGrant(grant.UserId!.Value, grant.OrgId, grant.Scopes, grant.Id, grant.Name, Personal: false);
        }

        return null;
    }
}
