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

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/login", async (LoginRequest request, UserManager<KeptUser> users, SignInManager<KeptUser> signIn, KeptDbContext db) =>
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

            return Results.Ok(await LoadCurrentUser(user, users, db));
        });

        auth.MapPost("/logout", async (SignInManager<KeptUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapGet("/api/me", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db) =>
        {
            var user = await users.GetUserAsync(principal);
            return user is null ? Results.Unauthorized() : Results.Ok(await LoadCurrentUser(user, users, db));
        }).RequireAuthorization();
    }

    internal static async Task<CurrentUserDto> LoadCurrentUser(KeptUser user, UserManager<KeptUser> users, KeptDbContext db)
    {
        var org = await db.Organisations.SingleAsync(o => o.Id == user.OrgId);
        // Login runs before the org is known for the request, so this query scopes itself explicitly.
        var teams = await db.Teams.IgnoreQueryFilters([KeptDbContext.OrgFilter])
            .Where(t => t.OrgId == user.OrgId && (t.ManagerId == user.Id || t.Members.Any(m => m.UserId == user.Id)))
            .OrderBy(t => t.Name)
            .Select(t => new TeamRefDto(t.Id, t.Name, t.ManagerId == user.Id))
            .ToListAsync();
        return CurrentUserDto.From(user, await users.GetRolesAsync(user), org, teams);
    }
}

public sealed class AuthModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) => app.MapAuthEndpoints();
}
