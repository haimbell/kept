using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

public sealed record ThreadTaskDto(Guid Id, string Title, WorkStatus Status, Guid? OwnerId, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt);

/// <summary>A thread Kept acted on in the person's own mailbox. Outside text (sender, subject) is marked external.</summary>
public sealed record MailThreadDto(
    Guid TriggerId,
    string SenderEmail,
    string? SenderName,
    string? Subject,
    string? ClientTier,
    DateTimeOffset OccurredAt,
    DateTimeOffset? RepliedAt,
    DateTimeOffset? ResolvedAt,
    bool SuggestDone,
    ThreadTaskDto? Task,
    bool External = true);

/// <summary>A reply that looks like it settles a task: Kept suggests done, the owner confirms.</summary>
public sealed record DoneSuggestionDto(Guid TriggerId, Guid TaskId, string Title, DateTimeOffset RepliedAt, Guid? RepliedByUserId, string? Url);

/// <summary>
/// The person's own view of what Kept read: <c>GET /api/mailbox/threads</c> lists every thread Kept acted on in
/// their mailbox (only theirs: managers never see this). Suggestions and confirmations close the loop.
/// </summary>
public sealed class MailboxModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/mailbox/threads", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var rows = await (
                    from t in db.TriggerThreads
                    where t.UserId == me.Id
                    join e in db.TriggerEvents on t.TriggerEventId equals e.Id
                    join w in db.WorkItems on e.Id equals w.TriggerEventId into ws
                    from w in ws.DefaultIfEmpty()
                    orderby e.OccurredAt descending
                    select new { t, e, w })
                .Take(200)
                .ToListAsync(ct);
            return Results.Ok(rows.Select(r => new MailThreadDto(
                r.e.Id, r.t.SenderEmail, r.t.SenderName, r.t.Subject, r.e.ClientTier, r.e.OccurredAt, r.t.RepliedAt, r.e.ResolvedAt,
                r.t.RepliedAt is not null && !r.t.SuggestionDismissed && r.e.ResolvedAt is null && r.w != null && r.w.Status == WorkStatus.Open,
                r.w is null ? null : new ThreadTaskDto(r.w.Id, r.w.Title, r.w.Status, r.w.OwnerId, r.w.TargetAt, r.w.DeadlineAt))));
        }).RequireAuthorization();

        app.MapGet("/api/triggers/suggestions", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var rows = await (
                    from w in db.WorkItems
                    where w.Status == WorkStatus.Open && w.TriggerEventId != null
                    join e in db.TriggerEvents on w.TriggerEventId equals e.Id
                    where e.ResolvedAt == null
                    join t in db.TriggerThreads on e.Id equals t.TriggerEventId
                    where t.RepliedAt != null && !t.SuggestionDismissed && (w.OwnerId == me.Id || t.RepliedByUserId == me.Id)
                    select new DoneSuggestionDto(e.Id, w.Id, w.Title, t.RepliedAt!.Value, t.RepliedByUserId, w.SourceUrl))
                .ToListAsync(ct);
            return Results.Ok(rows.DistinctBy(r => r.TriggerId));
        }).RequireAuthorization();

        // Confirm: the task is done, the trigger resolved at the reply's time, and the response time recorded.
        app.MapPost("/api/triggers/{id:guid}/done", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var trigger = await db.TriggerEvents.SingleOrDefaultAsync(e => e.Id == id, ct);
            var task = trigger is null ? null : await db.WorkItems.SingleOrDefaultAsync(w => w.TriggerEventId == id, ct);
            if (trigger is null || task is null) return Results.NotFound();
            var threads = await db.TriggerThreads.Where(t => t.TriggerEventId == id).ToListAsync(ct);
            var reply = threads.Where(t => t.RepliedAt is not null).OrderBy(t => t.RepliedAt).FirstOrDefault();
            var mayConfirm = task.OwnerId == me.Id || reply?.RepliedByUserId == me.Id || (task.OwnerId is null && me.IsManager);
            if (!mayConfirm) return Results.Forbid();
            if (trigger.ResolvedAt is not null) return Results.NoContent();

            var now = clock.GetUtcNow();
            trigger.ResolvedAt = reply?.RepliedAt ?? now;
            trigger.ResponseSeconds = (int)Math.Max(0, (trigger.ResolvedAt.Value - trigger.OccurredAt).TotalSeconds);
            // A shared inbox credits whoever answered.
            if (reply?.RepliedByUserId is { } replier && replier != task.OwnerId)
            {
                task.OwnerId = replier;
            }

            if (task.Status == WorkStatus.Open)
            {
                task.Status = WorkStatus.Done;
                task.CompletedAt = now;
                task.UpdatedAt = now;
                db.PlanEvents.Add(new PlanEvent { WorkItemId = task.Id, ActorId = me.Id, UserId = task.OwnerId, Kind = PlanEventKind.Completed, Reason = reply is null ? null : "Reply seen in the thread", At = now });
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization();

        app.MapPost("/api/triggers/{id:guid}/dismiss", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var task = await db.WorkItems.AsNoTracking().SingleOrDefaultAsync(w => w.TriggerEventId == id, ct);
            if (task is null) return Results.NotFound();
            if (task.OwnerId != me.Id) return Results.Forbid();
            await db.TriggerThreads.Where(t => t.TriggerEventId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.SuggestionDismissed, true), ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }
}
