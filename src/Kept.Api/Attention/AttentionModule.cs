using System.Security.Claims;
using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

public sealed record AttentionTaskDto(Guid Id, string Title, Horizon Horizon, int Rank, IReadOnlyList<string> Tags, int EffectiveEffortSeconds, int? ManagerEffortSeconds,
    DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, TriggerRefDto? Trigger, PolicyRefDto? Policy);

/// <summary>An unassigned mission, with where it would land in your week if you took it.</summary>
public sealed record UnassignedDto(AttentionTaskDto Task, FitSummaryDto? Fit);

/// <summary>A task someone gave you: accept with your own estimate and time, propose another, or decline.</summary>
public sealed record ToAcceptDto(AttentionTaskDto Task, string? From, FitSummaryDto? Fit);

/// <summary>A commitment that came due undone: "what happened, and when instead?"</summary>
public sealed record MissedDto(Guid CommitmentId, AttentionTaskDto Task, DateTimeOffset DueAt, FitSummaryDto? Fit);

/// <summary>For managers: someone on your team moved work past the window, or answered a miss.</summary>
public sealed record TeamItemDto(Guid PlanEventId, PlanEventKind Kind, Guid TaskId, string TaskTitle, Guid UserId, string Person,
    string? ReasonCode, string? Reason, IReadOnlyList<SpanDto> After, DateTimeOffset At);

public sealed record HandledDto(Guid TaskId, string Title, PlanEventKind Kind, DateTimeOffset At);

public sealed record AttentionDto(IReadOnlyList<UnassignedDto> Unassigned, IReadOnlyList<ToAcceptDto> ToAccept, IReadOnlyList<MissedDto> Missed,
    IReadOnlyList<TeamItemDto> Team, IReadOnlyList<HandledDto> HandledToday);

public sealed record DismissRequest(Guid? WorkItemId = null, Guid? PlanEventId = null);

/// <summary>
/// Needs attention: GET /api/attention lists the items (rules in <see cref="AttentionItems"/>), each with the
/// capacity check for you. POST /api/attention/missions/{id}/claim takes an unassigned mission: first claim wins,
/// and only with room for it in its window. POST /api/attention/dismiss sets one aside ("Not me", "Seen").
/// </summary>
public sealed class AttentionModule : IEndpointModule
{
    private const int FitLimit = 6;

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/attention", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            var today = me.Today(clock);

            var unassigned = await AttentionItems.Unassigned(db, me).AsNoTracking()
                .OrderBy(i => i.TargetAt ?? i.DeadlineAt ?? DateTimeOffset.MaxValue).ThenByDescending(i => i.CreatedAt).Take(30).ToListAsync(ct);
            var toAccept = await AttentionItems.ToAccept(db, me).AsNoTracking().OrderByDescending(i => i.CreatedAt).Take(30).ToListAsync(ct);
            var missed = await AttentionItems.Missed(db, me, now).AsNoTracking().OrderByDescending(c => c.DueAt).Take(30).ToListAsync(ct);
            var missedIds = missed.Select(c => c.WorkItemId).ToList();
            var missedTasks = await db.WorkItems.AsNoTracking().Where(i => missedIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
            var team = await AttentionItems.Team(db, me, now).AsNoTracking().OrderByDescending(e => e.At).Take(30).ToListAsync(ct);

            var all = unassigned.Concat(toAccept).Concat(missedTasks.Values).ToList();
            var (triggers, policies) = await MemberWork.PoliciesAsync(db, all, ct);
            AttentionTaskDto Brief(WorkItem i) => new(i.Id, i.Title, i.Horizon, i.Rank, i.Tags, i.EffectiveEffortSeconds, i.ManagerEffortSeconds,
                i.TargetAt, i.DeadlineAt, MemberWork.Trigger(i, triggers), MemberWork.Policy(i, triggers, policies));

            var peopleIds = toAccept.Select(i => i.CreatedById).Concat(team.Select(e => e.UserId!.Value)).Distinct().ToList();
            var people = await db.Users.AsNoTracking().Where(u => peopleIds.Contains(u.Id) && u.OrgId == me.OrgId).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
            var teamTaskIds = team.Select(e => e.WorkItemId!.Value).Distinct().ToList();
            var teamTitles = await db.WorkItems.AsNoTracking().Where(i => teamTaskIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Title, ct);

            // The dry run for the first few of each kind: "you could take it at 11:00".
            var fits = 0;
            async Task<FitSummaryDto?> Fit(WorkItem item, int? effort = null) =>
                fits++ < FitLimit * 3 ? await MemberWork.FitAsync(planning, me.Id, today, MemberWork.Candidate(item, now, effort), ct) : null;

            var unassignedDtos = new List<UnassignedDto>();
            foreach (var item in unassigned)
            {
                unassignedDtos.Add(new UnassignedDto(Brief(item), unassignedDtos.Count < FitLimit ? await Fit(item) : null));
            }

            var acceptDtos = new List<ToAcceptDto>();
            foreach (var item in toAccept)
            {
                acceptDtos.Add(new ToAcceptDto(Brief(item), people.GetValueOrDefault(item.CreatedById), acceptDtos.Count < FitLimit ? await Fit(item) : null));
            }

            var missedDtos = new List<MissedDto>();
            foreach (var c in missed.Where(c => missedTasks.ContainsKey(c.WorkItemId)))
            {
                // When instead: a fresh slot from now, ignoring the passed deadline.
                var task = missedTasks[c.WorkItemId];
                var probe = new WorkItem { Id = task.Id, Title = task.Title, OrgId = task.OrgId, CreatedById = task.CreatedById, EffortSeconds = c.EstimateSeconds > 0 ? c.EstimateSeconds : task.EffectiveEffortSeconds, MinBlockMinutes = task.MinBlockMinutes, Splittable = task.Splittable, ContextId = task.ContextId, Horizon = Horizon.Today, Rank = task.Rank };
                missedDtos.Add(new MissedDto(c.Id, Brief(task), c.DueAt, missedDtos.Count < FitLimit ? await Fit(probe) : null));
            }

            var teamDtos = team.Where(e => teamTitles.ContainsKey(e.WorkItemId!.Value)).Select(e => new TeamItemDto(e.Id, e.Kind, e.WorkItemId!.Value, teamTitles[e.WorkItemId!.Value],
                e.UserId!.Value, people.GetValueOrDefault(e.UserId!.Value) ?? "", e.ReasonCode, e.Reason, MemberWork.ParseSpans(e.After), e.At)).ToList();

            var startOfDay = Core.Scheduling.PlanningCalendar.At(today, TimeOnly.MinValue, me.TimeZone);
            PlanEventKind[] handledKinds = [PlanEventKind.Claimed, PlanEventKind.Committed, PlanEventKind.Declined, PlanEventKind.Missed];
            var handled = await db.PlanEvents.AsNoTracking()
                .Where(e => e.ActorId == me.Id && e.At >= startOfDay && e.WorkItemId != null && handledKinds.Contains(e.Kind))
                .OrderByDescending(e => e.At).Take(30)
                .Join(db.WorkItems, e => e.WorkItemId!.Value, i => i.Id, (e, i) => new { i.Id, i.Title, e.Kind, e.At })
                .ToListAsync(ct);

            return Results.Ok(new AttentionDto(unassignedDtos, acceptDtos, missedDtos, teamDtos,
                [.. handled.OrderByDescending(h => h.At).Select(h => new HandledDto(h.Id, h.Title, h.Kind, h.At))]));
        }).RequireAuthorization();

        app.MapPost("/api/attention/missions/{id:guid}/claim", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            var item = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            if (item.OwnerId is not null || item.Status != WorkStatus.Open)
            {
                return Results.Conflict(new { code = "taken" });
            }

            // Capacity first: only someone with room in the window may take it.
            var fit = await MemberWork.FitAsync(planning, me.Id, me.Today(clock), MemberWork.Candidate(item, now), ct);
            if (!fit.Fits)
            {
                return Results.Conflict(new { code = "noRoom", fit });
            }

            // First claim wins: the update only lands while nobody owns it.
            var claimed = await db.WorkItems.Where(i => i.Id == id && i.OwnerId == null && i.Status == WorkStatus.Open)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.OwnerId, me.Id).SetProperty(i => i.UpdatedAt, now), ct);
            if (claimed == 0)
            {
                return Results.Conflict(new { code = "taken" });
            }

            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Claimed, At = now });
            await db.SaveChangesAsync(ct);
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
            return Results.Ok(fit);
        }).RequireAuthorization();

        app.MapPost("/api/attention/dismiss", async (DismissRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            if ((request.WorkItemId is null) == (request.PlanEventId is null))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["workItemId"] = ["Give a task or a plan event."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            if (request.WorkItemId is { } task)
            {
                if (!await AttentionItems.Unassigned(db, me).AnyAsync(i => i.Id == task, ct))
                {
                    return Results.NotFound();
                }
            }
            else if (!await AttentionItems.Team(db, me, now).AnyAsync(e => e.Id == request.PlanEventId, ct))
            {
                return Results.NotFound();
            }

            db.AttentionDismissals.Add(new AttentionDismissal { OrgId = me.OrgId, UserId = me.Id, WorkItemId = request.WorkItemId, PlanEventId = request.PlanEventId, At = now });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }
}
