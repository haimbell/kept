using System.Security.Claims;
using Kept.Api.Acceptance;
using Kept.Api.Attention;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <param name="SeenAt">When they opened it (the push or the task), or null: a signal, not a reply.</param>
/// <param name="Reminders">Reminders that included it, the first push not counted.</param>
public sealed record WaitingTaskDto(Guid TaskId, string Title, string? From, DateTimeOffset WaitingSince, int Reminders, DateTimeOffset? LastRemindedAt,
    DateTimeOffset? SeenAt, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt);

/// <param name="LevelId">Their reminder level (the org's default unless their manager set one).</param>
public sealed record WaitingPersonDto(Guid UserId, string Name, Guid LevelId, bool LevelIsDefault, IReadOnlyList<WaitingTaskDto> Waiting);

public sealed record CantByThenDto(Guid TaskId, string Title, Guid UserId, string Person, string? Reason, DateTimeOffset At);

public sealed record TeamWaitingDto(IReadOnlyList<WaitingPersonDto> People, IReadOnlyList<CantByThenDto> CantByThen, IReadOnlyList<ReminderLevelDto> Levels);

/// <summary>
/// GET /api/teams/{id}/waiting: for the team's manager (or an admin), what is waiting for each member's reply, since
/// when, how many reminders went out and whether they have seen it; and the "can't by then" replies of the last week
/// with their reasons. The members don't see any of this about themselves.
/// </summary>
public sealed class TeamWaitingModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/teams/{id:guid}/waiting", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager)
            {
                return Results.Forbid();
            }

            var team = await me.ManagedTeams(db).AsNoTracking().Include(t => t.Members).SingleOrDefaultAsync(t => t.Id == id, ct);
            if (team is null)
            {
                return await db.Teams.AnyAsync(t => t.Id == id, ct) ? Results.Forbid() : Results.NotFound();
            }

            var now = clock.GetUtcNow();
            var memberIds = team.Members.Select(m => m.UserId).Where(u => u != me.Id).ToList();
            var names = await db.Users.AsNoTracking().Where(u => memberIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
            var levels = await ReminderLevelsModule.ListAsync(db, ct);
            var defaultLevel = levels.First(l => l.IsDefault).Id;
            var assigned = await db.ReminderAssignments.AsNoTracking().Where(a => memberIds.Contains(a.UserId)).ToDictionaryAsync(a => a.UserId, a => a.LevelId, ct);

            var people = new List<WaitingPersonDto>();
            foreach (var userId in memberIds.Where(names.ContainsKey).OrderBy(u => names[u]))
            {
                var person = new Actor(userId, me.OrgId, me.TimeZoneId, IsManager: false, IsAdmin: false);
                var waiting = await AttentionItems.ToAccept(db, person).AsNoTracking()
                    .OrderBy(i => i.CreatedAt).Take(30)
                    .Select(i => new
                    {
                        i.Id, i.Title, i.Private, i.UpdatedAt, i.TargetAt, i.DeadlineAt,
                        From = db.Users.Where(u => u.Id == i.CreatedById).Select(u => u.DisplayName).FirstOrDefault(),
                        Row = db.TaskAcceptances.FirstOrDefault(a => a.WorkItemId == i.Id && a.UserId == userId),
                    })
                    .ToListAsync(ct);
                var level = assigned.TryGetValue(userId, out var l) && levels.Any(x => x.Id == l) ? l : defaultLevel;
                people.Add(new WaitingPersonDto(userId, names[userId], level, level == defaultLevel, [.. waiting.Select(w => new WaitingTaskDto(
                    w.Id, w.Private ? WorkItem.PrivateTitle : w.Title, w.From, w.Row?.WaitingSince ?? w.UpdatedAt, w.Row?.Reminders ?? 0, w.Row?.LastRemindedAt,
                    w.Row?.SeenAt, w.TargetAt, w.DeadlineAt))]));
            }

            var since = now - AttentionItems.TeamLookback;
            var cant = await db.PlanEvents.AsNoTracking()
                .Where(e => e.Kind == PlanEventKind.CantByThen && e.At >= since && e.UserId != null && memberIds.Contains(e.UserId.Value) && e.WorkItemId != null)
                .OrderByDescending(e => e.At).Take(30)
                .Join(db.WorkItems, e => e.WorkItemId!.Value, i => i.Id, (e, i) => new { i.Id, i.Title, i.Private, UserId = e.UserId!.Value, e.Reason, e.At })
                .ToListAsync(ct);
            return Results.Ok(new TeamWaitingDto(people, [.. cant.Select(c => new CantByThenDto(c.Id, c.Private ? WorkItem.PrivateTitle : c.Title, c.UserId,
                names.GetValueOrDefault(c.UserId, ""), c.Reason, c.At))], levels));
        }).RequireAuthorization();
}
