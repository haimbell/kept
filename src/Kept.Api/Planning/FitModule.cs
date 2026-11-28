using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Teams;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

public sealed record FitRequest(
    string? Title,
    int EffortSeconds,
    Guid? UserId = null,
    DateOnly? Date = null,
    TimeClass? TimeClass = null,
    Horizon? Horizon = null,
    int? Rank = null,
    int? MinBlockMinutes = null,
    bool? Splittable = null,
    Guid? ContextId = null,
    DateTimeOffset? TargetAt = null,
    DateTimeOffset? DeadlineAt = null,
    DateTimeOffset? NotBefore = null);

/// <summary>A move the new work would cause. Title is null when the caller may not see that task (it shows as busy).</summary>
public sealed record FitMoveDto(Guid? TaskId, string? Title, MoveKind Kind, MoveCause Cause, IReadOnlyList<SpanDto> Before, IReadOnlyList<SpanDto> After);

public sealed record FitDto(bool Fits, IReadOnlyList<SpanDto> Placement, int MissingMinutes, RiskKind? Risk, IReadOnlyList<FitMoveDto> Moves);

/// <summary>
/// POST /api/plan/fit: the capacity check. "Does this fit, and what moves?" for yourself, or (managers) for someone
/// in your org. Nothing is saved.
/// </summary>
public sealed class FitModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/plan/fit", async (FitRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var userId = request.UserId ?? me.Id;
            if (!await db.Users.AnyAsync(u => u.Id == userId && u.OrgId == me.OrgId, ct))
            {
                return Results.NotFound();
            }

            // Managers check the people in the teams they manage; admins anyone in the org.
            if (userId != me.Id && !(me.IsManager && await me.CanSeePersonAsync(db, userId, ct)))
            {
                return Results.Forbid();
            }

            if (request.EffortSeconds is <= 0 or > WorkItem.MaxEffortSeconds || request.Rank is < 0 or > 100 || request.MinBlockMinutes is < 1 or > 1440)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["effortSeconds"] = ["Give an effort up to 7 days, a rank 0–100 and a minimum block up to a day."] });
            }

            var deadlineBound = request.TimeClass == TimeClass.DeadlineBound || (request.TimeClass is null && (request.TargetAt ?? request.DeadlineAt) is not null);
            var candidate = new SchedTask
            {
                Id = Guid.CreateVersion7(),
                TimeClass = deadlineBound ? TimeClass.DeadlineBound : TimeClass.Flexible,
                RemainingMinutes = (int)Math.Ceiling(request.EffortSeconds / 60.0),
                MinBlockMinutes = request.MinBlockMinutes ?? WorkItem.DefaultMinBlockMinutes,
                Splittable = request.Splittable ?? false,
                ContextId = request.ContextId,
                Horizon = request.Horizon ?? Horizon.ThisWeek,
                Rank = request.Rank ?? WorkItem.DefaultRank,
                TargetAt = request.TargetAt,
                DeadlineAt = request.DeadlineAt,
                NotBefore = request.NotBefore,
                CreatedAt = clock.GetUtcNow(),
            };

            var (inputs, fit) = await planning.FitAsync(userId, request.Date ?? me.Today(clock), candidate, ct);
            string? Visible(Guid? taskId) =>
                taskId is { } t && inputs.Tasks.TryGetValue(t, out var task) && (userId == me.Id || task.CreatedById == me.Id) ? task.Title : null;
            static List<SpanDto> Spans(IEnumerable<Interval> i) => [.. i.Select(x => new SpanDto(x.Start, x.End))];
            return Results.Ok(new FitDto(
                fit.Fits,
                Spans(fit.Placement),
                fit.MissingMinutes,
                fit.Risk?.Kind,
                [.. fit.Moves.Where(m => m.Kind != MoveKind.Added).Select(m => new FitMoveDto(m.TaskId, Visible(m.TaskId), m.Kind,
                    m.Cause == MoveCause.Constant && userId != me.Id ? MoveCause.Reshuffled : m.Cause, Spans(m.Before), Spans(m.After)))]));
        }).RequireAuthorization();
}
