using System.Security.Claims;
using Kept.Api.Auth;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>access: member, manager or admin (each includes the ones before it).</summary>
public sealed record PersonDto(Guid Id, string Name, string Email, string? JobRole, string Access, IReadOnlyList<Guid> TeamIds);

public sealed record CreatePersonRequest(string DisplayName, string Email, string? JobRole, string? Access);

public sealed record UpdatePersonRequest(string? JobRole, string? Access);

/// <summary>The new person and the one-time password to hand them (they can also sign in with SSO when it is set up).</summary>
public sealed record CreatedPersonDto(PersonDto Person, string TemporaryPassword);

/// <summary>A reset password: the new one-time password to hand the person, shown this once.</summary>
public sealed record ResetPasswordDto(string TemporaryPassword);

/// <summary>
/// The org's people, for team and target pickers (managers and admins), plus minimal admin: add a person,
/// set their job role (used by role targets) and their access level, and reset a lost password. New and reset people
/// get a one-time password and must set their own on first sign-in. Never any salary: Kept doesn't store it.
/// </summary>
public sealed class PeopleModule : IEndpointModule
{
    private static readonly string[] Levels = ["member", "manager", "admin"];

    public void Map(IEndpointRouteBuilder app)
    {
        var people = app.MapGroup("/api/people").RequireAuthorization();

        people.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            return me.IsManager ? Results.Ok(await LoadAsync(db, me.OrgId, null, ct)) : Results.Forbid();
        });

        people.MapPost("/", async (CreatePersonRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var errors = Validate(request.JobRole, request.Access);
            var email = request.Email?.Trim() ?? "";
            var name = request.DisplayName?.Trim() ?? "";
            if (name.Length is 0 or > 200)
            {
                errors["displayName"] = ["Required, at most 200 characters."];
            }

            if (email.Length is 0 or > 256 || !email.Contains('@'))
            {
                errors["email"] = ["Give an email address."];
            }
            else if (await users.FindByEmailAsync(email) is not null)
            {
                errors["email"] = ["Someone already uses this email."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == me.OrgId, ct);
            var user = new KeptUser
            {
                OrgId = me.OrgId,
                UserName = email,
                Email = email,
                DisplayName = name,
                Language = org.DefaultLanguage,
                TimeZone = org.TimeZone,
                JobRole = Clean(request.JobRole),
                MustChangePassword = true,
            };
            var password = OneTimePassword.New();
            var created = await users.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = [.. created.Errors.Select(e => e.Description)] });
            }

            await users.AddToRolesAsync(user, RolesFor(request.Access ?? "member"));
            return Results.Created($"/api/people/{user.Id}", new CreatedPersonDto((await LoadAsync(db, me.OrgId, user.Id, ct)).Single(), password));
        });

        people.MapPut("/{id:guid}", async (Guid id, UpdatePersonRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.OrgId == me.OrgId, ct);
            if (user is null)
            {
                return Results.NotFound();
            }

            var errors = Validate(request.JobRole, request.Access);
            if (request.Access is not null && id == me.Id && request.Access != "admin")
            {
                errors["access"] = ["You can't remove your own admin access."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            user.JobRole = Clean(request.JobRole);
            await users.UpdateAsync(user);
            if (request.Access is { } access)
            {
                var wanted = RolesFor(access);
                var current = await users.GetRolesAsync(user);
                await users.RemoveFromRolesAsync(user, current.Except(wanted));
                await users.AddToRolesAsync(user, wanted.Except(current));
            }

            return Results.Ok((await LoadAsync(db, me.OrgId, id, ct)).Single());
        });

        // A new one-time password in place of a lost one. It also lifts a lockout from too many wrong tries; the
        // person's other sessions end when their cookie is next checked (the security stamp changes).
        people.MapPost("/{id:guid}/reset-password", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id && u.OrgId == me.OrgId, ct);
            if (user is null)
            {
                return Results.NotFound();
            }

            var password = OneTimePassword.New();
            if (await users.HasPasswordAsync(user))
            {
                await users.RemovePasswordAsync(user);
            }

            var added = await users.AddPasswordAsync(user, password);
            if (!added.Succeeded)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [.. added.Errors.Select(e => e.Description)] });
            }

            user.MustChangePassword = true;
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            await users.UpdateAsync(user);
            return Results.Ok(new ResetPasswordDto(password));
        });
    }

    private static string? Clean(string? jobRole) => string.IsNullOrWhiteSpace(jobRole) ? null : jobRole.Trim();

    private static Dictionary<string, string[]> Validate(string? jobRole, string? access)
    {
        var errors = new Dictionary<string, string[]>();
        if (jobRole?.Trim().Length > 100)
        {
            errors["jobRole"] = ["At most 100 characters."];
        }

        if (access is not null && !Levels.Contains(access))
        {
            errors["access"] = ["Use member, manager or admin."];
        }

        return errors;
    }

    private static string[] RolesFor(string access) => access switch
    {
        "admin" => [Roles.Admin, Roles.Manager, Roles.Member],
        "manager" => [Roles.Manager, Roles.Member],
        _ => [Roles.Member],
    };

    internal static async Task<List<PersonDto>> LoadAsync(KeptDbContext db, Guid orgId, Guid? only, CancellationToken ct)
    {
        var people = await db.Users.AsNoTracking()
            .Where(u => u.OrgId == orgId && (only == null || u.Id == only))
            .OrderBy(u => u.DisplayName)
            .Select(u => new { u.Id, u.DisplayName, u.Email, u.JobRole })
            .ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();
        var roles = await db.UserRoles.Where(r => ids.Contains(r.UserId))
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Name })
            .ToListAsync(ct);
        var teams = await db.TeamMembers.AsNoTracking().Where(m => ids.Contains(m.UserId)).Select(m => new { m.UserId, m.TeamId }).ToListAsync(ct);
        string Access(Guid id)
        {
            var mine = roles.Where(r => r.UserId == id).Select(r => r.Name).ToList();
            return mine.Contains(Roles.Admin) ? "admin" : mine.Contains(Roles.Manager) ? "manager" : "member";
        }

        return [.. people.Select(p => new PersonDto(p.Id, p.DisplayName, p.Email ?? "", p.JobRole, Access(p.Id),
            [.. teams.Where(t => t.UserId == p.Id).Select(t => t.TeamId)]))];
    }
}
