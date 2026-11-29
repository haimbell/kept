using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Teams;
using Kept.Api.Templates;
using Kept.Core.Localisation;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Setup;

public sealed record SetupTeamRef(Guid Id, string Name);

/// <summary>GET: the team setup made for the admin, or null (none yet, it was deleted, or a solo organisation).</summary>
public sealed record SetupTeamView(SetupTeamRef? Team);

/// <param name="Template">The team template key ("support").</param>
/// <param name="Name">The team's name; null or blank uses the template's ("Support").</param>
/// <param name="Policies">Also add the template's policies that aren't there yet, as with any template.</param>
public sealed record SetupTeamRequest(string Template, string? Name, bool Policies);

/// <summary>
/// Setup step "Your team &amp; week", for an admin of an organisation: what their own team does becomes a real team.
/// Saving makes the team (named after the template unless given a name), with the admin as a member and its
/// manager, and gives it the template's load range; the organisation keeps its own range. Saving again (another
/// template, another name) updates that same team. A solo organisation has no teams: there the template sets the
/// organisation's range, through <c>/api/templates/teams/{key}/apply</c>.
/// </summary>
public sealed class SetupTeamModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup/team", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var teamId = await db.Users.Where(u => u.Id == me.Id).Select(u => u.SetupTeamId).SingleAsync(ct);
            var team = teamId is null ? null : await db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => new SetupTeamRef(t.Id, t.Name)).SingleOrDefaultAsync(ct);
            return new SetupTeamView(team);
        }).RequireAuthorization();

        app.MapPut("/api/setup/team", async (SetupTeamRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsAdmin)
            {
                return Results.Forbid();
            }

            if (TemplateCatalog.Team(request.Template ?? "") is not { } template)
            {
                return Results.NotFound();
            }

            if (await db.Organisations.Where(o => o.Id == me.OrgId).Select(o => o.Mode).SingleAsync(ct) == OrgMode.Solo)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["template"] = ["A solo organisation has no teams."] });
            }

            var user = await db.Users.SingleAsync(u => u.Id == me.Id, ct);
            var language = user.Language;
            var team = user.SetupTeamId is { } id ? await db.Teams.SingleOrDefaultAsync(t => t.Id == id, ct) : null;
            var name = string.IsNullOrWhiteSpace(request.Name) ? template.Name.In(language) : request.Name.Trim();
            if (name.Length > 200)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["At most 200 characters."] });
            }

            if (await db.Teams.AnyAsync(t => t.Name == name && (team == null || t.Id != team.Id), ct))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["A team with that name exists."] });
            }

            if (team is null)
            {
                team = new Team { OrgId = me.OrgId, Name = name };
                db.Teams.Add(team);
                user.SetupTeamId = team.Id;
            }

            team.Name = name;
            team.ManagerId = me.Id;
            if (!await db.TeamMembers.AnyAsync(m => m.TeamId == team.Id && m.UserId == me.Id, ct))
            {
                db.TeamMembers.Add(new TeamMember { OrgId = me.OrgId, TeamId = team.Id, UserId = me.Id });
            }

            user.SetupTemplate = template.Key;
            await TemplateWriter.RangeAsync(db, me.OrgId, team.Id, template.TargetMin, template.TargetMax, template.TargetNote.In(language), ct);
            if (request.Policies)
            {
                foreach (var policyKey in template.Policies)
                {
                    await TemplateWriter.PolicyAsync(db, me.OrgId, TemplateCatalog.Policy(policyKey)!, language, ct);
                }
            }

            await db.SaveChangesAsync(ct);
            await TeamsModule.EnsureManagerRoleAsync(me.Id, users, ct);
            return Results.Ok(new SetupTeamRef(team.Id, team.Name));
        }).RequireAuthorization();
    }
}
