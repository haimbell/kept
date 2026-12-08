using Kept.Api.Live;
using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Alerts;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

public sealed record AlertDto(Guid Id, AlertKind Kind, AlertLevel Level, string Text, Guid? TaskId, DateTimeOffset? SlotStart, DateTimeOffset? SlotEnd, DateTimeOffset? DueAt, DateTimeOffset CreatedAt, bool Read);

/// <summary><c>/api/alerts</c>: the person's own alerts, newest first. Delivery channels (push, email) build on these rows.</summary>
public sealed class AlertsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/alerts", async (bool? unread, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var q = db.Alerts.AsNoTracking().Where(a => a.UserId == me.Id);
            if (unread == true) q = q.Where(a => a.ReadAt == null);
            var list = await q.OrderByDescending(a => a.CreatedAt).Take(100)
                .Select(a => new AlertDto(a.Id, a.Kind, a.Level, a.Text, a.WorkItemId, a.SlotStart, a.SlotEnd, a.DueAt, a.CreatedAt, a.ReadAt != null))
                .ToListAsync(ct);
            return Results.Ok(list);
        }).RequireAuthorization();

        app.MapPost("/api/alerts/{id:guid}/read", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, ILiveNotifier live, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var now = clock.GetUtcNow();
            var n = await db.Alerts.Where(a => a.Id == id && a.UserId == me.Id && a.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(a => a.ReadAt, now), ct);
            if (n > 0) live.Changed(me.OrgId, LiveTopics.Attention, me.Id);
            return n == 0 && !await db.Alerts.AnyAsync(a => a.Id == id && a.UserId == me.Id, ct) ? Results.NotFound() : Results.NoContent();
        }).RequireAuthorization();
    }
}
