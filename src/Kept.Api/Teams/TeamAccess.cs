using Kept.Api.Platform;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// Who may see whom. Admins see the whole org; a manager sees the teams they manage and the people in them,
/// never other teams; a member sees only themselves ("view as my manager"). Everything is org-scoped already.
/// </summary>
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

    /// <summary>A manager's view of someone: allowed for the people they manage, and for yourself.</summary>
    public static async Task<bool> CanSeePersonAsync(this Actor me, KeptDbContext db, Guid userId, CancellationToken ct = default) =>
        (userId == me.Id && await db.Users.AnyAsync(u => u.Id == userId && u.OrgId == me.OrgId, ct))
        || await me.ManagedPeople(db).AnyAsync(id => id == userId, ct);
}
