using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Tasks;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <param name="SignalId">The signal the rule is made from ("ignore this kind").</param>
public sealed record NewIntakeRule(Guid SignalId, IntakeRuleAction Action = IntakeRuleAction.Ignore, IntakeRuleScope Scope = IntakeRuleScope.Auto);

/// <param name="Similar">Also ignore things like it from now on: a rule made from the newest signal behind the task.</param>
public sealed record NotRelevantRequest(bool Similar = false, IntakeRuleScope Scope = IntakeRuleScope.Auto);

/// <summary>
/// The person's own intake rules (<c>/api/intake/rules</c>: list, make one from a signal, delete) and a task's source
/// chips (<c>GET /api/tasks/{id}/sources</c>), and "Not relevant" from the task (<c>POST /api/tasks/{id}/not-relevant</c>).
/// Rules are private to their owner.
/// </summary>
public sealed class IntakeRulesModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var rules = app.MapGroup("/api/intake/rules").RequireAuthorization();

        rules.MapGet("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var list = await db.IntakeRules.AsNoTracking().Where(r => r.UserId == me.Id).OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
            return Results.Ok(list.Select(IntakeFeedbackService.Dto));
        });

        rules.MapPost("/", async (NewIntakeRule request, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IncomingQueries queries,
            IntakeFeedbackService feedback, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var row = await queries.FindAsync(me, request.SignalId, ct);
            if (row is null || row.UserId != me.Id) return Results.NotFound();
            var rule = await feedback.RuleAsync(me, row, request.Action, request.Scope, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(IntakeFeedbackService.Dto(rule));
        });

        rules.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var deleted = await db.IntakeRules.Where(r => r.Id == id && r.UserId == me.Id).ExecuteDeleteAsync(ct);
            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });

        // The same as Not relevant in the Incoming feed, from the task itself and on any day: drops it, and with Similar adds the rule.
        app.MapPost("/api/tasks/{id:guid}/not-relevant", async (Guid id, NotRelevantRequest request, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            IntakeFeedbackService feedback, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var task = await me.FindVisibleTaskAsync(db, id);
            if (task is null) return Results.NotFound();
            var row = await DismissableSignalAsync(db, me, task, ct);
            if (row is null) return Results.Conflict(new { code = "notFromIntake" });
            return Results.Ok(await feedback.ApplyAsync(me, row, IntakeFeedback.NotRelevant, null, request.Scope, ct, makeRule: request.Similar));
        }).RequireAuthorization();

        app.MapGet("/api/tasks/{id:guid}/sources", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IncomingQueries queries, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var task = await me.FindVisibleTaskAsync(db, id);
            if (task is null) return Results.NotFound();
            // A manager may see the task, but the sources of someone else's work are theirs (titles of their mail and chats).
            if (task.OwnerId is { } owner && owner != me.Id) return Results.Ok(Array.Empty<SourceChipDto>());
            var chips = (await queries.SourcesAsync([id], ct)).GetValueOrDefault(id, []);
            if (chips.Count == 0 && task.SourceUrl is { } url) chips.Add(new SourceChipDto("link", null, url));
            return Results.Ok(chips);
        }).RequireAuthorization();
    }

    /// <summary>
    /// What "Not relevant" on a task acts on: the newest of the person's own signals behind their open task. None when
    /// the task is someone else's, closed, owned by a response policy, or didn't come from their tools.
    /// </summary>
    internal static async Task<IncomingSignal?> DismissableSignalAsync(KeptDbContext db, Actor me, WorkItem task, CancellationToken ct) =>
        task.OwnerId != me.Id || task.Status != WorkStatus.Open || task.TriggerEventId is not null
            ? null
            : await db.IncomingSignals.Where(s => s.WorkItemId == task.Id && s.UserId == me.Id).OrderByDescending(s => s.OccurredAt).FirstOrDefaultAsync(ct);
}
