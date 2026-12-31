using System.Security.Claims;
using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Routines;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

public sealed record AttentionTaskDto(Guid Id, string Title, Horizon Horizon, int Rank, IReadOnlyList<string> Tags, int EffectiveEffortSeconds, int? ManagerEffortSeconds,
    DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, TriggerRefDto? Trigger, PolicyRefDto? Policy);

/// <summary>An unassigned mission, with where it would land in your week if you took it.</summary>
public sealed record UnassignedDto(AttentionTaskDto Task, FitSummaryDto? Fit);

/// <summary>A task someone gave you: accept with your own estimate and the time Kept proposes, pick a time, or say you can't by then.</summary>
/// <param name="From">Who gave it to you; null when a source did (see <paramref name="Source"/>).</param>
/// <param name="Held">The time Kept is holding for it in your plan, tentatively, until you reply (empty when none).</param>
/// <param name="Source">A source asked: "Fireflies · Weekly catch-up". Answered with Accept, Pick a time or Not relevant (nobody to hand it back to).</param>
public sealed record ToAcceptDto(AttentionTaskDto Task, string? From, FitSummaryDto? Fit, IReadOnlyList<SpanDto>? Held = null, string? Source = null);

/// <summary>A commitment that came due undone: "what happened, and when instead?"</summary>
/// <param name="Placed">Where the plan has already put the rest of it, from now (empty when nowhere): "Kept moved it to 14:15",
/// which the person confirms as their new time. The dry run (<paramref name="Fit"/>) is only for work that isn't placed.</param>
public sealed record MissedDto(Guid CommitmentId, AttentionTaskDto Task, DateTimeOffset DueAt, FitSummaryDto? Fit, IReadOnlyList<SpanDto>? Placed = null);

/// <summary>For managers: someone on your team moved work past the window, or answered a miss.</summary>
public sealed record TeamItemDto(Guid PlanEventId, PlanEventKind Kind, Guid TaskId, string TaskTitle, Guid UserId, string Person,
    string? ReasonCode, string? Reason, IReadOnlyList<SpanDto> After, DateTimeOffset At);

public sealed record HandledDto(Guid TaskId, string Title, PlanEventKind Kind, DateTimeOffset At);

public sealed record AttentionDto(IReadOnlyList<UnassignedDto> Unassigned, IReadOnlyList<ToAcceptDto> ToAccept, IReadOnlyList<MissedDto> Missed,
    IReadOnlyList<TeamItemDto> Team, IReadOnlyList<HandledDto> HandledToday, IReadOnlyList<RoutineDto> Routines, IReadOnlyList<DoesntFitDto> DoesntFit);

/// <param name="Date">pickDate: the day, for the person who does it.</param>
/// <param name="PersonId">giveTo: whom to give it to.</param>
public sealed record DoesntFitRequest(FrameMissAnswer? Answer, DateOnly? Date = null, Guid? PersonId = null);

public sealed record DismissRequest(Guid? WorkItemId = null, Guid? PlanEventId = null);

/// <summary>
/// Needs attention: GET /api/attention lists the items (rules in <see cref="AttentionItems"/>), each with the
/// capacity check for you; routines to accept come in Routines (accepted at /api/routines/{id}/accept). POST /api/attention/missions/{id}/claim takes an unassigned mission: first claim wins,
/// and only with room for it in its window. POST /api/attention/doesnt-fit/{id} answers for a task you gave that doesn't
/// fit in time (<see cref="FrameMissService"/>). POST /api/attention/dismiss sets one aside ("Not me", "Seen").
/// </summary>
public sealed class AttentionModule : IEndpointModule
{
    private const int FitLimit = 6;

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/attention", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, RoutineService routines, FrameMissService misses, TimeProvider clock, CancellationToken ct) =>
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
            // A report's private task (from their personal account) shows only as busy.
            var teamTitles = await db.WorkItems.AsNoTracking().Where(i => teamTaskIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.Private && i.OwnerId != me.Id ? WorkItem.PrivateTitle : i.Title, ct);

            // The dry run for the first few of each kind: "you could take it at 11:00".
            var fits = 0;
            async Task<FitSummaryDto?> Fit(SchedTask candidate) =>
                fits++ < FitLimit * 3 ? await MemberWork.FitAsync(planning, me.Id, today, candidate, ct) : null;

            // A mission whose window has passed is checked from now, the way taking it would place it.
            var unassignedDtos = new List<UnassignedDto>();
            foreach (var item in unassigned)
            {
                unassignedDtos.Add(new UnassignedDto(Brief(item), unassignedDtos.Count < FitLimit ? await Fit(MemberWork.ClaimCandidate(item, now)) : null));
            }

            // Already in the plan, tentatively: Accept takes that time; the dry run is only for what isn't placed.
            var acceptIds = toAccept.Select(i => i.Id).ToList();
            var held = (await db.ScheduledBlocks.AsNoTracking().Where(b => b.UserId == me.Id && b.WorkItemId != null && acceptIds.Contains(b.WorkItemId.Value) && b.End > now)
                .OrderBy(b => b.Start).Select(b => new { Task = b.WorkItemId!.Value, b.Start, b.End }).ToListAsync(ct))
                .GroupBy(b => b.Task).ToDictionary(g => g.Key, g => g.Select(b => new SpanDto(b.Start, b.End)).ToList());
            var sources = await AttentionItems.SourcesAsync(db, toAccept, ct);
            var acceptDtos = new List<ToAcceptDto>();
            foreach (var item in toAccept)
            {
                var spans = held.GetValueOrDefault(item.Id) ?? [];
                acceptDtos.Add(new ToAcceptDto(Brief(item), item.CreatedById == me.Id ? null : people.GetValueOrDefault(item.CreatedById),
                    spans.Count == 0 && acceptDtos.Count < FitLimit ? await Fit(MemberWork.Candidate(item, now)) : null, spans, sources.GetValueOrDefault(item.Id)));
            }

            // The planner keeps placing missed work (past its target, RuleBasedScheduler), so most misses already have a new time.
            var placed = (await db.ScheduledBlocks.AsNoTracking().Where(b => b.UserId == me.Id && b.WorkItemId != null && missedIds.Contains(b.WorkItemId.Value) && b.End > now)
                .OrderBy(b => b.Start).Select(b => new { Task = b.WorkItemId!.Value, b.Start, b.End }).ToListAsync(ct))
                .GroupBy(b => b.Task).ToDictionary(g => g.Key, g => g.Select(b => new SpanDto(b.Start, b.End)).ToList());
            var missedDtos = new List<MissedDto>();
            foreach (var c in missed.Where(c => missedTasks.ContainsKey(c.WorkItemId)))
            {
                // When instead: where the plan already has it, else a fresh slot from now, ignoring the passed deadline.
                var task = missedTasks[c.WorkItemId];
                var spans = placed.GetValueOrDefault(task.Id) ?? [];
                var probe = new WorkItem { Id = task.Id, Title = task.Title, OrgId = task.OrgId, CreatedById = task.CreatedById, EffortSeconds = c.EstimateSeconds > 0 ? c.EstimateSeconds : task.EffectiveEffortSeconds, MinBlockMinutes = task.MinBlockMinutes, Splittable = task.Splittable, ContextId = task.ContextId, Horizon = Horizon.Today, Rank = task.Rank };
                missedDtos.Add(new MissedDto(c.Id, Brief(task), c.DueAt, spans.Count == 0 && missedDtos.Count < FitLimit ? await Fit(MemberWork.Candidate(probe, now)) : null, spans));
            }

            var teamDtos = team.Where(e => teamTitles.ContainsKey(e.WorkItemId!.Value)).Select(e => new TeamItemDto(e.Id, e.Kind, e.WorkItemId!.Value, teamTitles[e.WorkItemId!.Value],
                e.UserId!.Value, people.GetValueOrDefault(e.UserId!.Value) ?? "", e.ReasonCode, e.Reason, MemberWork.ParseSpans(e.After), e.At)).ToList();

            var startOfDay = Core.Scheduling.PlanningCalendar.At(today, TimeOnly.MinValue, me.TimeZone);
            PlanEventKind[] handledKinds = [PlanEventKind.Claimed, PlanEventKind.Committed, PlanEventKind.Declined, PlanEventKind.CantByThen, PlanEventKind.Missed];
            var handled = await db.PlanEvents.AsNoTracking()
                .Where(e => e.ActorId == me.Id && e.At >= startOfDay && e.WorkItemId != null && handledKinds.Contains(e.Kind))
                .OrderByDescending(e => e.At).Take(30)
                .Join(db.WorkItems, e => e.WorkItemId!.Value, i => i.Id, (e, i) => new { i.Id, i.Title, e.Kind, e.At })
                .ToListAsync(ct);

            var routinesToAccept = await AttentionItems.RoutinesToAccept(db, me).AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(30).ToListAsync(ct);

            return Results.Ok(new AttentionDto(unassignedDtos, acceptDtos, missedDtos, teamDtos,
                [.. handled.OrderByDescending(h => h.At).Select(h => new HandledDto(h.Id, h.Title, h.Kind, h.At))],
                await routines.DtosAsync(me, routinesToAccept, ct), await misses.ListAsync(me, ct)));
        }).RequireAuthorization();

        app.MapPost("/api/attention/doesnt-fit/{id:guid}", async (Guid id, DoesntFitRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            FrameMissService misses, CancellationToken ct) =>
        {
            if (request.Answer is not { } answer || !Enum.IsDefined(answer))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["answer"] = ["Use planThen, pickDate or giveTo."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var result = await misses.AnswerAsync(me, id, answer, request.Date, request.PersonId, ct);
            return result.Status switch
            {
                FrameAnswerStatus.Ok => Results.Ok(new { result.Placed, result.StillDoesntFit }),
                FrameAnswerStatus.NotFound => Results.NotFound(),
                FrameAnswerStatus.NotAllowed => Results.Forbid(),
                _ => Results.ValidationProblem(answer switch
                {
                    FrameMissAnswer.GiveTo => new() { ["personId"] = ["Pick someone else in your organisation."] },
                    FrameMissAnswer.PickDate => new() { ["date"] = ["Pick a day from today up to 90 days ahead."] },
                    _ => new Dictionary<string, string[]> { ["answer"] = ["There is no date to suggest any more. Pick one."] },
                }),
            };
        }).RequireAuthorization();

        app.MapPost("/api/attention/missions/{id:guid}/claim", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var result = await MissionClaim.ClaimAsync(db, planning, me, id, clock, ct);
            return result.Outcome switch
            {
                ClaimOutcome.NotFound => Results.NotFound(),
                ClaimOutcome.Taken => Results.Conflict(new { code = "taken" }),
                ClaimOutcome.NoRoom => Results.Conflict(new { code = "noRoom", fit = result.Fit }),
                _ => Results.Ok(result.Fit),
            };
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
