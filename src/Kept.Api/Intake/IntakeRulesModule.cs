using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Tasks;
using Kept.Core.Intake;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <param name="SignalId">The signal the rule is made from ("ignore this kind").</param>
public sealed record NewIntakeRule(Guid SignalId, IntakeRuleAction Action = IntakeRuleAction.Ignore, IntakeRuleScope Scope = IntakeRuleScope.Auto);

/// <summary>
/// The person's own intake rules (<c>/api/intake/rules</c>: list, make one from a signal, delete) and a task's source
/// chips (<c>GET /api/tasks/{id}/sources</c>). Rules are private to their owner.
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
}
