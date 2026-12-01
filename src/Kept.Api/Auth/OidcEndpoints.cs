using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Kept.Api.Auth;

public static class OidcEndpoints
{
    public static AuthenticationBuilder AddKeptOidc(this AuthenticationBuilder auth, OidcOptions oidc)
    {
        if (!oidc.Enabled)
        {
            return auth;
        }

        return auth.AddOpenIdConnect(OidcOptions.Scheme, oidc.DisplayName, o =>
        {
            o.SignInScheme = IdentityConstants.ExternalScheme;
            o.Authority = oidc.Authority;
            o.ClientId = oidc.ClientId;
            o.ClientSecret = oidc.ClientSecret;
            o.RequireHttpsMetadata = oidc.RequireHttpsMetadata;
            o.ResponseType = "code";
            o.UsePkce = true;
            o.Scope.Clear();
            o.Scope.Add("openid");
            o.Scope.Add("profile");
            o.Scope.Add("email");
            o.GetClaimsFromUserInfoEndpoint = true;
            // Come back with a GET (not form_post) so Lax cookies survive the cross-site hop from the provider.
            o.ResponseMode = "query";
            o.CorrelationCookie.SameSite = SameSiteMode.Lax;
            o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.NonceCookie.SameSite = SameSiteMode.Lax;
            o.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
    }

    public static void MapOidcEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/auth/providers", (IOptions<OidcOptions> oidc) =>
            Results.Ok(new { oidc = oidc.Value.Enabled ? new { name = oidc.Value.DisplayName } : null }));

        var group = app.MapGroup("/api/auth/oidc");

        group.MapGet("/login", (IOptions<OidcOptions> oidc) => oidc.Value.Enabled
            ? Results.Challenge(new AuthenticationProperties { RedirectUri = "/api/auth/oidc/callback" }, [OidcOptions.Scheme])
            : Results.NotFound());

        group.MapGet("/callback", async (HttpContext http, OidcAccounts accounts, SignInManager<KeptUser> signIn, LastActive lastActive, KeptDbContext db) =>
        {
            var external = await http.AuthenticateAsync(IdentityConstants.ExternalScheme);
            await http.SignOutAsync(IdentityConstants.ExternalScheme);
            var user = external.Succeeded ? await accounts.ResolveAsync(external.Principal) : null;
            if (user is null)
            {
                return Results.Redirect("/login?error=sso");
            }

            await signIn.SignInAsync(user, isPersistent: true, authenticationMethod: OidcOptions.Scheme);
            await lastActive.TouchAsync(db, user.Id, http.RequestAborted);
            return Results.Redirect("/");
        });
    }
}

public sealed class OidcModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) => app.MapOidcEndpoints();
}
