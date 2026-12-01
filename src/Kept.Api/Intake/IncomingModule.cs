using System.Security.Claims;
using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <param name="Kind">notRelevant, notNow or wrong.</param>
/// <param name="Scope">How wide the rule is: auto (channel, else sender), channel, sender or kind.</param>
public sealed record FeedbackRequest(IntakeFeedback Kind, string? Note = null, IntakeRuleScope Scope = IntakeRuleScope.Auto);

/// <summary>
/// The Incoming feed: <c>GET /api/incoming</c> lists the person's recent signals and what intake did with each
/// (created, linked, ignored and why, on the calendar) with source chips; feedback, and confirming a "done in the
/// source" suggestion. Only the person's own signals: a manager never sees a member's.
/// </summary>
public sealed class IncomingModule : IEndpointModule
{
    public const int MaxPageSize = 100;

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/incoming").RequireAuthorization();

        group.MapGet("/", async (int? page, int? pageSize, string? provider, string? outcome, DateTimeOffset? since, bool? today,
            ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IncomingQueries queries, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var size = Math.Clamp(pageSize ?? 50, 1, MaxPageSize);
            var number = Math.Max(1, page ?? 1);
            var query = queries.Visible(me).AsNoTracking();
            if (provider is { Length: > 0 }) query = query.Where(s => s.Provider == provider);
            if (outcome is { Length: > 0 })
            {
                if (!Enum.TryParse<IntakeOutcome>(outcome, ignoreCase: true, out var o))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["outcome"] = ["Use pending, created, linked, ignored or calendar."] });
                }

                query = query.Where(s => s.Outcome == o);
            }

            if (today == true) since = IncomingQueries.StartOfToday(me, clock);
            if (since is { } from) query = query.Where(s => s.ReceivedAt >= from);
            var rows = await query.OrderByDescending(s => s.ReceivedAt).ThenByDescending(s => s.Id)
                .Skip((number - 1) * size).Take(size + 1).ToListAsync(ct);
            var items = await queries.DtosAsync(me, [.. rows.Take(size)], ct);
            return Results.Ok(new IncomingPageDto(items, number, size, rows.Count > size));
        });

        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IncomingQueries queries, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var row = await queries.FindAsync(me, id, ct);
            return row is null ? Results.NotFound() : Results.Ok((await queries.DtosAsync(me, [row], ct))[0]);
        });

        group.MapPost("/{id:guid}/feedback", async (Guid id, FeedbackRequest request, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            IncomingQueries queries, IntakeFeedbackService feedback, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (request.Kind == IntakeFeedback.None)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Use notRelevant, notNow or wrong."] });
            }

            var row = await queries.FindAsync(me, id, ct);
            if (row is null) return Results.NotFound();
            return Results.Ok(await feedback.ApplyAsync(me, row, request.Kind, request.Note, request.Scope, ct));
        });

        // Confirm a "done in the source" suggestion: the task is done; for a policy task the trigger is resolved at the reply.
        group.MapPost("/{id:guid}/done", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IncomingQueries queries,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var row = await queries.FindAsync(me, id, ct);
            if (row is null) return Results.NotFound();
            var item = row.WorkItemId is { } w ? await db.WorkItems.SingleOrDefaultAsync(x => x.Id == w, ct) : null;
            if (item is null) return Results.Conflict(new { code = "noTask" });
            var mayConfirm = item.OwnerId == me.Id || row.ResolvedByUserId == me.Id || (item.OwnerId is null && me.IsManager);
            if (!mayConfirm) return Results.Forbid();

            var now = clock.GetUtcNow();
            if (item.TriggerEventId is { } triggerId && await db.TriggerEvents.SingleOrDefaultAsync(e => e.Id == triggerId, ct) is { ResolvedAt: null } trigger)
            {
                trigger.ResolvedAt = row.ResolvedAt ?? now;
                trigger.ResponseSeconds = (int)Math.Max(0, (trigger.ResolvedAt.Value - trigger.OccurredAt).TotalSeconds);
                // A shared inbox credits whoever answered.
                if (row.ResolvedByUserId is { } replier && replier != item.OwnerId) item.OwnerId = replier;
            }

            if (item.Status == WorkStatus.Open)
            {
                item.Status = WorkStatus.Done;
                item.CompletedAt = now;
                item.UpdatedAt = now;
                db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, ActorId = me.Id, UserId = item.OwnerId, Kind = PlanEventKind.Completed, Reason = $"Done in {Core.Intake.IntakeRules.ProviderName(row.Provider)}", At = now });
            }

            await db.IncomingSignals.Where(s => s.WorkItemId == item.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.SuggestDone, false), ct);
            await db.SaveChangesAsync(ct);
            if (item.OwnerId is { } owner) await MemberWork.ReplanAsync(planning, owner, ct, me.Today(clock));
            return Results.NoContent();
        });

        // Keep it open: the source said done, the person says not yet. Kept stops suggesting it.
        group.MapPost("/{id:guid}/keep-open", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IncomingQueries queries, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var row = await queries.FindAsync(me, id, ct);
            if (row is null) return Results.NotFound();
            var item = row.WorkItemId is { } w ? await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == w, ct) : null;
            if (item is null) return Results.Conflict(new { code = "noTask" });
            if (item.OwnerId != me.Id) return Results.Forbid();
            row.SuggestDone = false;
            if (item.TriggerEventId is { } t)
            {
                await db.TriggerThreads.Where(x => x.TriggerEventId == t).ExecuteUpdateAsync(s => s.SetProperty(x => x.SuggestionDismissed, true), ct);
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}
