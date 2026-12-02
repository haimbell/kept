using Kept.Api.Platform;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// Who may see whom. Admins see the whole org; a manager sees the teams they manage and the people in them,
/// never other teams; a member sees only themselves ("view as my manager"). Everything is org-scoped already.
/// </summary>
/// <summary>Who the Team screen is about: one team (Team) or everyone the caller manages (Team null).</summary>
public sealed record TeamScope(Team? Team, List<Guid> People);

public static class TeamAccess
{
    /// <summary>The teams the actor may open: all for an admin, the ones they manage otherwise.</summary>
    public static IQueryable<Team> ManagedTeams(this Actor me, KeptDbContext db) =>
        me.IsAdmin ? db.Teams : db.Teams.Where(t => t.ManagerId == me.Id);

    public static Task<bool> CanManageTeamAsync(this Actor me, KeptDbContext db, Guid teamId, CancellationToken ct = default) =>
        me.ManagedTeams(db).AnyAsync(t => t.Id == teamId, ct);

    /// <summary>The people the actor may see as a manager: members of the teams they manage (any org user for an admin).</summary>
    public static IQueryable<Guid> ManagedPeople(this Actor me, KeptDbContext db) =>
        me.IsAdmin
            ? db.Users.Where(u => u.OrgId == me.OrgId).Select(u => u.Id)
            : db.TeamMembers.Where(m => db.Teams.Any(t => t.Id == m.TeamId && t.ManagerId == me.Id)).Select(m => m.UserId);

    /// <summary>
    /// The people on the Team screen, for a team id or "all": that team's members, or everyone the actor manages, each
    /// once (themselves only as a member of one of their teams; their own plan is on Today). An error result when they
    /// aren't a manager, may not open that team, or there's no such team.
    /// </summary>
    public static async Task<(TeamScope? Scope, IResult? Error)> TeamScopeAsync(this Actor me, KeptDbContext db, string scope, CancellationToken ct = default)
    {
        if (!me.IsManager)
        {
            return (null, Results.Forbid());
        }

        if (scope == "all")
        {
            var onATeam = await db.TeamMembers.AnyAsync(m => m.UserId == me.Id && me.ManagedTeams(db).Any(t => t.Id == m.TeamId), ct);
            var ids = await me.ManagedPeople(db).Distinct().ToListAsync(ct);
            return (new TeamScope(null, [.. ids.Where(u => u != me.Id || onATeam)]), null);
        }

        if (!Guid.TryParse(scope, out var id))
        {
            return (null, Results.NotFound());
        }

        var team = await me.ManagedTeams(db).AsNoTracking().Include(t => t.Members).SingleOrDefaultAsync(t => t.Id == id, ct);
        return team is null
            ? (null, await db.Teams.AnyAsync(t => t.Id == id, ct) ? Results.Forbid() : Results.NotFound())
            : (new TeamScope(team, [.. team.Members.Select(m => m.UserId)]), null);
    }

    /// <summary>A manager's view of someone: allowed for the people they manage, and for yourself.</summary>
    public static async Task<bool> CanSeePersonAsync(this Actor me, KeptDbContext db, Guid userId, CancellationToken ct = default) =>
        (userId == me.Id && await db.Users.AnyAsync(u => u.Id == userId && u.OrgId == me.OrgId, ct))
        || await me.ManagedPeople(db).AnyAsync(id => id == userId, ct);
}
