using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Auth;

public static class AuthEndpoints
{
    public sealed record LoginRequest(string Email, string Password);

    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/login", async (LoginRequest request, UserManager<KeptUser> users, SignInManager<KeptUser> signIn, KeptDbContext db, LastActive lastActive, CancellationToken ct) =>
        {
            var user = await users.FindByEmailAsync(request.Email ?? "");
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var result = await signIn.PasswordSignInAsync(user, request.Password ?? "", isPersistent: true, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                return Results.Unauthorized();
            }

            await lastActive.TouchAsync(db, user.Id, ct);
            return Results.Ok(await LoadCurrentUser(user, users, db, signedInWithSso: false));
        });

        // The person's own new password, in place of their current one (or an admin's one-time one). Someone who
        // only ever signed in with SSO has none yet, so they set one without a current password.
        auth.MapPost("/password", async (ChangePasswordRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, SignInManager<KeptUser> signIn, KeptDbContext db) =>
        {
            var user = await users.GetUserAsync(principal);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var current = request.CurrentPassword ?? "";
            var wanted = request.NewPassword ?? "";
            if (wanted.Length == 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["Give a new password."] });
            }

            if (wanted == current)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["Choose a password different from the current one."] });
            }

            var result = await users.HasPasswordAsync(user)
                ? await users.ChangePasswordAsync(user, current, wanted)
                : await users.AddPasswordAsync(user, wanted);
            if (!result.Succeeded)
            {
                var wrong = result.Errors.Where(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch)).Select(e => e.Description).ToArray();
                var weak = result.Errors.Where(e => e.Code != nameof(IdentityErrorDescriber.PasswordMismatch)).Select(e => e.Description).ToArray();
                var errors = new Dictionary<string, string[]>();
                if (wrong.Length > 0)
                {
                    errors["currentPassword"] = wrong;
                }

                if (weak.Length > 0)
                {
                    errors["newPassword"] = weak;
                }

                return Results.ValidationProblem(errors);
            }

            user.MustChangePassword = false;
            await users.UpdateAsync(user);
            // A fresh cookie: without the must-change flag, and with the new security stamp so this session survives.
            await signIn.RefreshSignInAsync(user);
            return Results.Ok(await LoadCurrentUser(user, users, db, PasswordChangeGate.SignedInWithSso(principal)));
        }).RequireAuthorization();

        auth.MapPost("/logout", async (SignInManager<KeptUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapGet("/api/me", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var user = await users.GetUserAsync(principal);
            return user is null ? Results.Unauthorized() : Results.Ok(await LoadCurrentUser(user, users, db, PasswordChangeGate.SignedInWithSso(principal)));
        }).RequireAuthorization();
    }

    /// <param name="signedInWithSso">An SSO session never has to set a Kept password, whatever the flag says.</param>
    internal static async Task<CurrentUserDto> LoadCurrentUser(KeptUser user, UserManager<KeptUser> users, KeptDbContext db, bool signedInWithSso)
    {
        var org = await db.Organisations.SingleAsync(o => o.Id == user.OrgId);
        // Login runs before the org is known for the request, so this query scopes itself explicitly.
        var teams = await db.Teams.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(t => t.OrgId == user.OrgId && (t.ManagerId == user.Id || t.Members.Any(m => m.UserId == user.Id)))
            .OrderBy(t => t.Name)
            .Select(t => new TeamRefDto(t.Id, t.Name, t.ManagerId == user.Id))
            .ToListAsync();
        return CurrentUserDto.From(user, await users.GetRolesAsync(user), org, teams, user.MustChangePassword && !signedInWithSso);
    }
}

public sealed class AuthModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) => app.MapAuthEndpoints();
}
