using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.People;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>A load range row. appliesTo is the team, role or person name (the org's name for the org row).</summary>
public sealed record TargetDto(
    Guid Id, LoadTargetScope Scope, Guid? TeamId, string? Role, Guid? UserId, string AppliesTo,
    IReadOnlyList<string> People, int MinPercent, int MaxPercent, DateOnly? Until, string? Note, bool CanEdit);

/// <summary>The range that applies to someone today and where it comes from (from: organisation, team, role or person).</summary>
public sealed record RangeDto(int MinPercent, int MaxPercent, LoadTargetScope From, string FromLabel, DateOnly? Until);

/// <summary>Someone with no range of their own: what they inherit. canSet: the caller may give them one.</summary>
public sealed record InheritedDto(Guid UserId, string Name, string? JobRole, RangeDto? Range, bool CanSet);

public sealed record TargetsDto(string OrgName, IReadOnlyList<TargetDto> Targets, IReadOnlyList<InheritedDto> Inheriting, IReadOnlyList<string> Roles, IReadOnlyList<TeamNameDto> Teams);

public sealed record TeamNameDto(Guid Id, string Name);

public sealed record CreateTargetRequest(LoadTargetScope Scope, Guid? TeamId, string? Role, Guid? UserId, int MinPercent, int MaxPercent, DateOnly? Until, string? Note);

public sealed record UpdateTargetRequest(int MinPercent, int MaxPercent, DateOnly? Until, string? Note);

/// <summary>
/// Capacity targets: healthy load ranges at org, team, role and person scope; the most specific wins. Admins set
/// any; a manager sets team ranges for the teams they manage and person ranges for their people. No salaries.
/// </summary>
public sealed class TargetsModule : IEndpointModule
{
    public const int MaxPercent = 150;

    public void Map(IEndpointRouteBuilder app)
    {
        var targets = app.MapGroup("/api/targets").RequireAuthorization();

        targets.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager)
            {
                return Results.Forbid();
            }

            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == me.OrgId, ct);
            var managedTeams = await me.ManagedTeams(db).Select(t => t.Id).ToListAsync(ct);
            var managedPeople = await me.ManagedPeople(db).Distinct().ToListAsync(ct);
            var all = await db.LoadTargets.AsNoTracking().ToListAsync(ct);
            var teams = await db.Teams.AsNoTracking().Include(t => t.Members).OrderBy(t => t.Name).ToListAsync(ct);
            var people = await db.Users.AsNoTracking().Where(u => u.OrgId == me.OrgId).OrderBy(u => u.DisplayName)
                .Select(u => new { u.Id, u.DisplayName, u.JobRole }).ToListAsync(ct);
            var name = people.ToDictionary(p => p.Id, p => p.DisplayName);
            var teamName = teams.ToDictionary(t => t.Id, t => t.Name);
            var teamsOf = teams.SelectMany(t => t.Members.Select(m => (m.UserId, t.Id))).ToLookup(x => x.UserId, x => x.Id);

            bool Visible(LoadTarget t) => me.IsAdmin || t.Scope switch
            {
                LoadTargetScope.Team => managedTeams.Contains(t.TeamId!.Value),
                LoadTargetScope.Person => managedPeople.Contains(t.UserId!.Value),
                _ => true,
            };

            string Label(LoadTarget t) => t.Scope switch
            {
                LoadTargetScope.Team => teamName.GetValueOrDefault(t.TeamId!.Value, ""),
                LoadTargetScope.Role => t.Role!,
                LoadTargetScope.Person => name.GetValueOrDefault(t.UserId!.Value, ""),
                _ => org.Name,
            };

            List<string> Covered(LoadTarget t) => t.Scope switch
            {
                LoadTargetScope.Team => [.. teams.Single(x => x.Id == t.TeamId).Members.Select(m => name.GetValueOrDefault(m.UserId, "")).Order()],
                LoadTargetScope.Role => [.. people.Where(p => string.Equals(p.JobRole, t.Role, StringComparison.OrdinalIgnoreCase)).Select(p => p.DisplayName)],
                _ => [],
            };

            var today = me.Today(clock);
            var rows = all.Where(Visible)
                .OrderBy(t => t.Scope).ThenBy(Label)
                .Select(t => new TargetDto(t.Id, t.Scope, t.TeamId, t.Role, t.UserId, Label(t), Covered(t), t.MinPercent, t.MaxPercent, t.Until, t.Note, CanEdit(me, t.Scope, t.TeamId, t.UserId, managedTeams, managedPeople)))
                .ToList();

            var withOwn = all.Where(t => t.Scope == LoadTargetScope.Person && (t.Until is null || t.Until >= today)).Select(t => t.UserId!.Value).ToHashSet();
            var inheriting = people
                .Where(p => !withOwn.Contains(p.Id) && (me.IsAdmin || managedPeople.Contains(p.Id)))
                .Select(p =>
                {
                    var range = LoadTargets.Resolve(all, p.Id, p.JobRole, [.. teamsOf[p.Id]], today);
                    var source = range is null ? null : all.Single(t => t.Id == range.TargetId);
                    return new InheritedDto(p.Id, p.DisplayName, p.JobRole,
                        range is null ? null : new RangeDto(range.MinPercent, range.MaxPercent, range.From, Label(source!), source!.Until),
                        CanEdit(me, LoadTargetScope.Person, null, p.Id, managedTeams, managedPeople));
                })
                .ToList();

            var roles = people.Select(p => p.JobRole).OfType<string>().Concat(all.Select(t => t.Role).OfType<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
            return Results.Ok(new TargetsDto(org.Name, rows, inheriting, roles,
                [.. teams.Where(t => me.IsAdmin || managedTeams.Contains(t.Id)).Select(t => new TeamNameDto(t.Id, t.Name))]));
        });

        targets.MapPost("/", async (CreateTargetRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager)
            {
                return Results.Forbid();
            }

            var errors = ValidateRange(request.MinPercent, request.MaxPercent, request.Note);
            var role = string.IsNullOrWhiteSpace(request.Role) ? null : request.Role.Trim();
            switch (request.Scope)
            {
                case LoadTargetScope.Organisation when request.TeamId is not null || role is not null || request.UserId is not null:
                case LoadTargetScope.Team when request.TeamId is null:
                case LoadTargetScope.Role when role is null or { Length: > 100 }:
                case LoadTargetScope.Person when request.UserId is null:
                    errors["scope"] = ["Give exactly the team, role or person the range is for."];
                    break;
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            if (request.Scope == LoadTargetScope.Team && !await db.Teams.AnyAsync(t => t.Id == request.TeamId, ct)
                || request.Scope == LoadTargetScope.Person && !await db.Users.AnyAsync(u => u.Id == request.UserId && u.OrgId == me.OrgId, ct))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["scope"] = ["That team or person isn't in your organisation."] });
            }

            var managedTeams = await me.ManagedTeams(db).Select(t => t.Id).ToListAsync(ct);
            var managedPeople = await me.ManagedPeople(db).Distinct().ToListAsync(ct);
            if (!CanEdit(me, request.Scope, request.TeamId, request.UserId, managedTeams, managedPeople))
            {
                return Results.Forbid();
            }

            var duplicate = request.Scope switch
            {
                LoadTargetScope.Organisation => db.LoadTargets.Where(t => t.Scope == LoadTargetScope.Organisation),
                LoadTargetScope.Team => db.LoadTargets.Where(t => t.Scope == LoadTargetScope.Team && t.TeamId == request.TeamId),
                LoadTargetScope.Role => db.LoadTargets.Where(t => t.Scope == LoadTargetScope.Role && t.Role!.ToLower() == role!.ToLower()),
                _ => db.LoadTargets.Where(t => t.Scope == LoadTargetScope.Person && t.UserId == request.UserId),
            };
            if (await duplicate.AnyAsync(ct))
            {
                return Results.Conflict();
            }

            var target = new LoadTarget
            {
                OrgId = me.OrgId,
                Scope = request.Scope,
                TeamId = request.Scope == LoadTargetScope.Team ? request.TeamId : null,
                Role = request.Scope == LoadTargetScope.Role ? role : null,
                UserId = request.Scope == LoadTargetScope.Person ? request.UserId : null,
                MinPercent = request.MinPercent,
                MaxPercent = request.MaxPercent,
                Until = request.Until,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            };
            db.LoadTargets.Add(target);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/targets/{target.Id}", new { target.Id });
        });

        targets.MapPut("/{id:guid}", async (Guid id, UpdateTargetRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var target = await db.LoadTargets.SingleOrDefaultAsync(t => t.Id == id, ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (!await CanEditAsync(me, target, db, ct))
            {
                return Results.Forbid();
            }

            var errors = ValidateRange(request.MinPercent, request.MaxPercent, request.Note);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            target.MinPercent = request.MinPercent;
            target.MaxPercent = request.MaxPercent;
            target.Until = request.Until;
            target.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        targets.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var target = await db.LoadTargets.SingleOrDefaultAsync(t => t.Id == id, ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (!await CanEditAsync(me, target, db, ct))
            {
                return Results.Forbid();
            }

            db.LoadTargets.Remove(target);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static async Task<bool> CanEditAsync(Actor me, LoadTarget target, KeptDbContext db, CancellationToken ct) =>
        me.IsAdmin
        || (me.IsManager && target.Scope switch
        {
            LoadTargetScope.Team => await me.CanManageTeamAsync(db, target.TeamId!.Value, ct),
            LoadTargetScope.Person => await me.ManagedPeople(db).AnyAsync(u => u == target.UserId, ct),
            _ => false,
        });

    private static bool CanEdit(Actor me, LoadTargetScope scope, Guid? teamId, Guid? userId, List<Guid> managedTeams, List<Guid> managedPeople) =>
        me.IsAdmin || (me.IsManager && scope switch
        {
            LoadTargetScope.Team => teamId is { } t && managedTeams.Contains(t),
            LoadTargetScope.Person => userId is { } u && managedPeople.Contains(u),
            _ => false,
        });

    private static Dictionary<string, string[]> ValidateRange(int min, int max, string? note)
    {
        var errors = new Dictionary<string, string[]>();
        if (min < 0 || max > MaxPercent || min > max)
        {
            errors["minPercent"] = [$"Give a range between 0 and {MaxPercent}%, the minimum no higher than the maximum."];
        }

        if (note?.Trim().Length > 300)
        {
            errors["note"] = ["At most 300 characters."];
        }

        return errors;
    }
}
