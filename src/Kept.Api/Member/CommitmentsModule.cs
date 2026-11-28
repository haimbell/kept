using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

public sealed record CommitRequest(DateTimeOffset DueAt, int? EstimateSeconds = null);

public sealed record DeclineRequest(string? Note = null);

/// <summary>"What happened, and when instead?"</summary>
public sealed record RescheduleRequest(DateTimeOffset DueAt, string? Note = null);

/// <summary>A week's commitments: kept of those that came due, plus the tasks moved past their window that week.</summary>
public sealed record CommitmentSummaryDto(int Kept, int Due, IReadOnlyList<Guid> PastWindowTaskIds);

/// <summary>
/// Commitments: accept a task with your own estimate and time (POST /api/tasks/{id}/commit), decline it back to
/// whoever asked (…/decline), answer a missed one with a new time (POST /api/commitments/{id}/reschedule), and the
/// week's tally (GET /api/commitments/summary?start=).
/// </summary>
public sealed class CommitmentsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/tasks/{id:guid}/commit", async (Guid id, CommitRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            if (request.DueAt <= now || request.DueAt > now.AddDays(90) || request.EstimateSeconds is <= 0 or > WorkItem.MaxEffortSeconds)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["dueAt"] = ["Pick a time from now up to 90 days ahead, and an estimate up to 7 days."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            if (await db.Commitments.AnyAsync(c => c.WorkItemId == id && c.State == CommitmentState.Open, ct))
            {
                return Results.Conflict();
            }

            if (request.EstimateSeconds is { } estimate)
            {
                item.EffortSeconds = estimate;
            }

            item.UpdatedAt = now;
            var commitment = new Commitment
            {
                OrgId = me.OrgId, WorkItemId = id, CommittedById = me.Id, DueAt = request.DueAt.ToUniversalTime(),
                EstimateSeconds = item.EffectiveEffortSeconds, State = CommitmentState.Open, CreatedAt = now,
            };
            db.Commitments.Add(commitment);
            db.PlanEvents.Add(new PlanEvent
            {
                OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Committed, At = now,
                Changed = request.EstimateSeconds is null ? [] : ["effortSeconds"],
                After = MemberWork.Spans([new SpanDto(commitment.DueAt, commitment.DueAt)]),
            });
            await db.SaveChangesAsync(ct);
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock), MemberWork.LocalDate(commitment.DueAt, me.TimeZone));
            return Results.Ok(new CommitmentRefDto(commitment.Id, commitment.DueAt, commitment.EstimateSeconds, commitment.State));
        }).RequireAuthorization();

        app.MapPost("/api/tasks/{id:guid}/decline", async (Guid id, DeclineRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            if (request.Note?.Length > MoveReasons.MaxNoteLength)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [$"Keep the note to {MoveReasons.MaxNoteLength} characters."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.CreatedById != me.Id && i.Status == WorkStatus.Open, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            if (await db.Commitments.AnyAsync(c => c.WorkItemId == id && c.State == CommitmentState.Open, ct))
            {
                return Results.Conflict(); // accepted already: move it or hand it over instead
            }

            var now = clock.GetUtcNow();
            // Back to whoever asked; they decide who takes it.
            item.OwnerId = item.CreatedById;
            item.UpdatedAt = now;
            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Declined, Reason = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(), At = now });
            await db.SaveChangesAsync(ct);
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapPost("/api/commitments/{id:guid}/reschedule", async (Guid id, RescheduleRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            if (request.DueAt <= now || request.DueAt > now.AddDays(90))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["dueAt"] = ["Pick a time from now up to 90 days ahead."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var commitment = await db.Commitments.SingleOrDefaultAsync(c => c.Id == id && c.CommittedById == me.Id, ct);
            var item = commitment is null ? null : await db.WorkItems.SingleOrDefaultAsync(i => i.Id == commitment.WorkItemId && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
            if (commitment is null || item is null)
            {
                return Results.NotFound();
            }

            var missed = commitment.State == CommitmentState.Missed || (commitment.State == CommitmentState.Open && commitment.DueAt < now);
            if (!missed)
            {
                return Results.Conflict();
            }

            // Past the company's window the manager sees the reason, so one is needed; inside it a note is optional.
            var pastWindow = MoveReasons.IsPastWindow(request.DueAt, MoveReasons.WindowEnd(item.DeadlineAt, commitment.DueAt));
            if (MoveReasons.Validate(pastWindow, pastWindow ? MoveReasons.Other : null, request.Note) is { } problem)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [problem] });
            }

            if (commitment.State == CommitmentState.Open)
            {
                commitment.State = CommitmentState.Missed;
                commitment.ClosedAt = now;
            }

            var next = new Commitment
            {
                OrgId = me.OrgId, WorkItemId = item.Id, CommittedById = me.Id, DueAt = request.DueAt.ToUniversalTime(),
                EstimateSeconds = commitment.EstimateSeconds, State = CommitmentState.Open, CreatedAt = now,
            };
            db.Commitments.Add(next);
            db.PlanEvents.Add(new PlanEvent
            {
                OrgId = me.OrgId, WorkItemId = item.Id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Missed, At = now,
                Reason = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                ReasonCode = pastWindow ? MoveReasons.Other : null,
                Before = MemberWork.Spans([new SpanDto(commitment.DueAt, commitment.DueAt)]),
                After = MemberWork.Spans([new SpanDto(next.DueAt, next.DueAt)]),
            });
            await db.SaveChangesAsync(ct);
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock), MemberWork.LocalDate(next.DueAt, me.TimeZone));
            return Results.Ok(new CommitmentRefDto(next.Id, next.DueAt, next.EstimateSeconds, next.State));
        }).RequireAuthorization();

        app.MapGet("/api/commitments/summary", async (DateOnly? start, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var monday = PlanningCalendar.WeekStart(start ?? me.Today(clock));
            var from = PlanningCalendar.At(monday, TimeOnly.MinValue, me.TimeZone);
            var to = PlanningCalendar.At(monday.AddDays(7), TimeOnly.MinValue, me.TimeZone);
            var now = clock.GetUtcNow();
            var due = await db.Commitments.AsNoTracking()
                .Where(c => c.CommittedById == me.Id && c.DueAt >= from && c.DueAt < to && c.State != CommitmentState.Renegotiated && (c.State != CommitmentState.Open || c.DueAt < now))
                .Select(c => c.State).ToListAsync(ct);
            var pastWindow = await db.PlanEvents.AsNoTracking()
                .Where(e => e.UserId == me.Id && e.Kind == PlanEventKind.MovedPastWindow && e.WorkItemId != null && e.At >= from.AddDays(-7) && e.At < to)
                .Select(e => e.WorkItemId!.Value).Distinct().ToListAsync(ct);
            return Results.Ok(new CommitmentSummaryDto(due.Count(s => s == CommitmentState.Kept), due.Count, pastWindow));
        }).RequireAuthorization();
    }
}
