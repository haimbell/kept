using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>One possible owner: can they fit it before its target (a dry run of their week), and how loaded they are.</summary>
public sealed record CandidateDto(Guid UserId, string Name, bool Fits, DateTimeOffset? Start, int? LoadPercent);

/// <summary>suggested: the least loaded of those who can fit it, or null when nobody can.</summary>
public sealed record SuggestionDto(Guid TaskId, Guid? Suggested, IReadOnlyList<CandidateDto> Candidates);

public sealed record AssignRequest(Guid UserId);

/// <summary>
/// Unassigned missions on the Team screen. First to claim wins (POST /api/tasks/{id}/claim); when nobody has by half
/// the window, Kept suggests the least-loaded team member who can fit it, and the manager confirms the assignment.
/// </summary>
public sealed class MissionsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var missions = app.MapGroup("/api/teams/{teamId:guid}/missions/{taskId:guid}").RequireAuthorization();

        missions.MapGet("/suggest", async (Guid teamId, Guid taskId, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TeamLoadService loads, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager || !await me.CanManageTeamAsync(db, teamId, ct))
            {
                return Results.Forbid();
            }

            var task = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == taskId && i.OwnerId == null && i.Status == WorkStatus.Open, ct);
            if (task is null)
            {
                return Results.NotFound();
            }

            var eligible = await EligibleAsync(db, teamId, task, ct);
            var people = eligible.Count == 0 ? [] : await loads.LoadAsync(eligible, me.Today(clock), await db.FirstDayAsync(me.Id, ct), 1, ct);
            var candidates = new List<CandidateDto>();
            foreach (var p in people)
            {
                var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TeamLoadService.Zone(p.TimeZone)).DateTime);
                var (_, fit) = await planning.FitAsync(p.UserId, today, Candidate(task, clock.GetUtcNow()), ct);
                candidates.Add(new CandidateDto(p.UserId, p.Name, fit.Fits, fit.Placement.Count > 0 ? fit.Placement.Min(x => x.Start) : null, p.Current.Percent));
            }

            var ordered = candidates.OrderByDescending(c => c.Fits).ThenBy(c => c.LoadPercent ?? int.MaxValue).ThenBy(c => c.Start).ThenBy(c => c.Name).ToList();
            return Results.Ok(new SuggestionDto(taskId, ordered.FirstOrDefault(c => c.Fits)?.UserId, ordered));
        });

        missions.MapPost("/assign", async (Guid teamId, Guid taskId, AssignRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users,
            KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!me.IsManager || !await me.CanManageTeamAsync(db, teamId, ct))
            {
                return Results.Forbid();
            }

            var task = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == taskId, ct);
            if (task is null)
            {
                return Results.NotFound();
            }

            if (!(await EligibleAsync(db, teamId, task, ct)).Contains(request.UserId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["Pick an eligible member of this team."] });
            }

            // Same race rule as claiming: whoever gets there first wins, so a claim since the suggestion is a conflict.
            var now = clock.GetUtcNow();
            var assigned = await db.WorkItems
                .Where(i => i.Id == taskId && i.OwnerId == null && i.Status == WorkStatus.Open)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.OwnerId, request.UserId).SetProperty(i => i.UpdatedAt, now), ct);
            if (assigned == 0)
            {
                return Results.Conflict();
            }

            db.PlanEvents.Add(new PlanEvent
            {
                OrgId = me.OrgId,
                WorkItemId = taskId,
                UserId = request.UserId,
                ActorId = me.Id,
                Kind = PlanEventKind.Claimed,
                Changed = ["ownerId"],
                Reason = "Assigned by the manager.",
                At = now,
            });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>Team members, narrowed by the policy that created the mission when it names people or a role.</summary>
    private static async Task<List<Guid>> EligibleAsync(KeptDbContext db, Guid teamId, WorkItem task, CancellationToken ct)
    {
        var members = await db.TeamMembers.Where(m => m.TeamId == teamId).Select(m => m.UserId).ToListAsync(ct);
        var policy = task.TriggerEventId is { } trigger
            ? await db.TriggerEvents.Where(t => t.Id == trigger && t.PolicyId != null)
                .Join(db.ResponsePolicies, t => t.PolicyId, p => p.Id, (t, p) => p).AsNoTracking().FirstOrDefaultAsync(ct)
            : null;
        if (policy is null)
        {
            return members;
        }

        if (policy.EligibleUserIds.Count > 0)
        {
            members = [.. members.Where(policy.EligibleUserIds.Contains)];
        }

        if (policy.EligibleRole is { } role)
        {
            var withRole = await db.Users.Where(u => members.Contains(u.Id) && u.JobRole != null && u.JobRole.ToLower() == role.ToLower()).Select(u => u.Id).ToListAsync(ct);
            members = withRole;
        }

        return members;
    }

    private static SchedTask Candidate(WorkItem t, DateTimeOffset now) => new()
    {
        Id = t.Id,
        TimeClass = t.TimeClass == TimeClass.DeadlineBound || (t.TargetAt ?? t.DeadlineAt) is not null ? TimeClass.DeadlineBound : TimeClass.Flexible,
        RemainingMinutes = (int)Math.Ceiling(t.EffectiveEffortSeconds / 60.0),
        MinBlockMinutes = t.MinBlockMinutes,
        Splittable = t.Splittable,
        ContextId = t.ContextId,
        Horizon = t.Horizon,
        Rank = t.Rank,
        TargetAt = t.TargetAt,
        DeadlineAt = t.DeadlineAt,
        NotBefore = t.NotBefore,
        CreatedAt = now,
    };
}
