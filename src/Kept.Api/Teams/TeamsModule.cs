using Kept.Api.Live;
using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

public sealed record PersonRefDto(Guid Id, string Name, string? JobRole);

public sealed record TeamDto(Guid Id, string Name, Guid? ManagerId, string? ManagerName, IReadOnlyList<PersonRefDto> Members);

public sealed record TeamRequest(string Name, Guid? ManagerId);

public sealed record TeamMembersRequest(Guid[] UserIds);

/// <summary>
/// Teams: list (managers get the teams they manage, admins all), create, rename, set the manager, delete (admins),
/// and set the members (admins, or the team's own manager).
/// </summary>
public sealed class TeamsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var teams = app.MapGroup("/api/teams").RequireAuthorization();

        teams.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager)
            {
                return Results.Forbid();
            }

            return Results.Ok(await LoadAsync(me.ManagedTeams(db), db, ct));
        });

        teams.MapPost("/", async (TeamRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var errors = await ValidateAsync(request, db, me, null, ct);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var team = new Team { OrgId = me.OrgId, Name = request.Name.Trim(), ManagerId = request.ManagerId };
            db.Teams.Add(team);
            await db.SaveChangesAsync(ct);
            await EnsureManagerRoleAsync(request.ManagerId, users, ct);
            return Results.Created($"/api/teams/{team.Id}", (await LoadAsync(db.Teams.Where(t => t.Id == team.Id), db, ct)).Single());
        });

        teams.MapPut("/{id:guid}", async (Guid id, TeamRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == id, ct);
            if (team is null)
            {
                return Results.NotFound();
            }

            var errors = await ValidateAsync(request, db, me, id, ct);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            team.Name = request.Name.Trim();
            team.ManagerId = request.ManagerId;
            await db.SaveChangesAsync(ct);
            await EnsureManagerRoleAsync(request.ManagerId, users, ct);
            return Results.Ok((await LoadAsync(db.Teams.Where(t => t.Id == id), db, ct)).Single());
        });

        teams.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, ILiveNotifier live, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            var deleted = await db.Teams.Where(t => t.Id == id).ExecuteDeleteAsync(ct);
            if (deleted > 0) live.Changed(me.OrgId, LiveTopics.Team);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });

        teams.MapPut("/{id:guid}/members", async (Guid id, TeamMembersRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanManageTeamAsync(db, id, ct))
            {
                return await db.Teams.AnyAsync(t => t.Id == id, ct) ? Results.Forbid() : Results.NotFound();
            }

            var wanted = (request.UserIds ?? []).Distinct().ToList();
            if (wanted.Count > 500 || await db.Users.CountAsync(u => wanted.Contains(u.Id) && u.OrgId == me.OrgId, ct) != wanted.Count)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["userIds"] = ["Pick people in your organisation."] });
            }

            var current = await db.TeamMembers.Where(m => m.TeamId == id).ToListAsync(ct);
            db.TeamMembers.RemoveRange(current.Where(m => !wanted.Contains(m.UserId)));
            db.TeamMembers.AddRange(wanted.Where(u => current.All(m => m.UserId != u)).Select(u => new TeamMember { OrgId = me.OrgId, TeamId = id, UserId = u }));
            await db.SaveChangesAsync(ct);
            return Results.Ok((await LoadAsync(db.Teams.Where(t => t.Id == id), db, ct)).Single());
        });
    }

    internal static async Task<List<TeamDto>> LoadAsync(IQueryable<Team> query, KeptDbContext db, CancellationToken ct)
    {
        var teams = await query.AsNoTracking().Include(t => t.Members).OrderBy(t => t.Name).ToListAsync(ct);
        var ids = teams.SelectMany(t => t.Members.Select(m => m.UserId)).Concat(teams.Where(t => t.ManagerId != null).Select(t => t.ManagerId!.Value)).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new PersonRefDto(u.Id, u.DisplayName, u.JobRole)).ToDictionaryAsync(p => p.Id, ct);
        return [.. teams.Select(t => new TeamDto(
            t.Id, t.Name, t.ManagerId, t.ManagerId is { } m && people.TryGetValue(m, out var manager) ? manager.Name : null,
            [.. t.Members.Select(x => people.GetValueOrDefault(x.UserId)).OfType<PersonRefDto>().OrderBy(p => p.Name)]))];
    }

    private static async Task<Dictionary<string, string[]>> ValidateAsync(TeamRequest request, KeptDbContext db, Actor me, Guid? self, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 200)
        {
            errors["name"] = ["Required, at most 200 characters."];
        }
        else if (await db.Teams.AnyAsync(t => t.Name == name && t.Id != self, ct))
        {
            errors["name"] = ["A team with that name exists."];
        }

        if (request.ManagerId is { } manager && !await db.Users.AnyAsync(u => u.Id == manager && u.OrgId == me.OrgId, ct))
        {
            errors["managerId"] = ["Pick someone in your organisation."];
        }

        return errors;
    }

    /// <summary>Managing a team needs the manager access role; it takes effect at their next sign-in.</summary>
    internal static async Task EnsureManagerRoleAsync(Guid? userId, UserManager<KeptUser> users, CancellationToken ct)
    {
        if (userId is not { } id || await users.FindByIdAsync(id.ToString()) is not { } user)
        {
            return;
        }

        ct.ThrowIfCancellationRequested();
        if (!await users.IsInRoleAsync(user, Roles.Manager))
        {
            await users.AddToRoleAsync(user, Roles.Manager);
        }
    }
}
