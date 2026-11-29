using System.Security.Claims;
using Kept.Infrastructure.Identity;

namespace Kept.Api.Auth;

/// <summary>
/// Holds someone signed in with an admin's one-time password at "set your own password": until they do, the API
/// answers 403 must-change-password to everything but who they are, the sign-in endpoints and the setup check the
/// web app makes first. Single sign-on needs no Kept password, so a session that came through OIDC is never held.
/// The flag rides on the cookie (see KeptClaimsPrincipalFactory), so this costs no lookup.
/// </summary>
public sealed class PasswordChangeGate(RequestDelegate next)
{
    public const string ProblemType = "must-change-password";

    public static bool Holds(ClaimsPrincipal principal) =>
        principal.HasClaim(c => c.Type == KeptClaims.MustChangePassword) && !SignedInWithSso(principal);

    public static bool SignedInWithSso(ClaimsPrincipal principal) => principal.FindFirstValue(ClaimTypes.AuthenticationMethod) == OidcOptions.Scheme;

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        var gated = (path.StartsWithSegments("/api") || path.StartsWithSegments("/oauth/authorize"))
            && !path.StartsWithSegments("/api/auth") && path != "/api/me" && path != "/api/setup";
        if (gated && Holds(context.User))
        {
            await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Set your own password first.", type: ProblemType).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
