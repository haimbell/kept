using System.Security.Claims;
using System.Text.Encodings.Web;
using Kept.Core.Access;
using Kept.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Kept.Api.Mcp;

/// <summary>
/// Bearer tokens for /mcp: personal access tokens and OAuth access tokens. The principal looks like the web app's
/// (user id, org claim, roles), but roles are cut down to the token's scopes: a token without the manager scope never
/// gets manager views, even for a manager. A 401 points the client at the protected-resource metadata (RFC 9728).
/// </summary>
public sealed class KeptTokenHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, McpTokens tokens, UserManager<KeptUser> users)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "KeptToken";
    public const string ScopeClaim = "scope";
    public const string ClientClaim = "kept:client";
    public const string ClientNameClaim = "kept:client_name";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var grant = await tokens.ValidateAsync(header["Bearer ".Length..].Trim(), Context.RequestAborted);
        if (grant is null)
        {
            return AuthenticateResult.Fail("invalid_token");
        }

        var user = await users.FindByIdAsync(grant.UserId.ToString());
        if (user is null || user.OrgId != grant.OrgId || (user.LockoutEnd is { } lockout && lockout > DateTimeOffset.UtcNow))
        {
            return AuthenticateResult.Fail("invalid_token");
        }

        var roles = await users.GetRolesAsync(user);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.UserName ?? user.Email ?? user.DisplayName),
            new(KeptClaims.OrgId, user.OrgId.ToString()),
            new(ClientClaim, grant.ClientId.ToString()),
            new(ClientNameClaim, grant.ClientName),
        };
        claims.AddRange(grant.Scopes.Select(s => new Claim(ScopeClaim, s)));
        claims.Add(new Claim(ClaimTypes.Role, Roles.Member));

        if (grant.Scopes.Contains(TokenScopes.ManagerViews) && (roles.Contains(Roles.Manager) || roles.Contains(Roles.Admin)))
        {
            claims.Add(new Claim(ClaimTypes.Role, Roles.Manager));
        }

        if (grant.Scopes.Contains(TokenScopes.Admin) && roles.Contains(Roles.Admin))
        {
            claims.Add(new Claim(ClaimTypes.Role, Roles.Admin));
        }

        var identity = new ClaimsIdentity(claims, SchemeName, ClaimTypes.Name, ClaimTypes.Role);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        var metadata = $"{OAuthModule.BaseUrl(Request)}/.well-known/oauth-protected-resource";
        var error = Request.Headers.Authorization.Count > 0 ? ", error=\"invalid_token\"" : "";
        Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{metadata}\"{error}";
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.Headers.WWWAuthenticate = "Bearer error=\"insufficient_scope\"";
        return Task.CompletedTask;
    }
}
