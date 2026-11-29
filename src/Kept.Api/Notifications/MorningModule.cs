using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

public sealed record MorningDto(Guid Id, DateOnly Date, string Text, bool Changed);

/// <summary>
/// The morning message on Today: GET /api/morning is today's, until dismissed (204 when there is none);
/// POST /api/morning/{id}/dismiss hides it. Made by <see cref="MorningService"/>.
/// </summary>
public sealed class MorningModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/morning", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var today = me.Today(clock);
            var message = await db.MorningMessages.AsNoTracking()
                .Where(m => m.UserId == me.Id && m.Date == today && m.DismissedAt == null)
                .Select(m => new MorningDto(m.Id, m.Date, m.Text, m.Changed))
                .SingleOrDefaultAsync(ct);
            return message is null ? Results.NoContent() : Results.Ok(message);
        }).RequireAuthorization();

        app.MapPost("/api/morning/{id:guid}/dismiss", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var now = clock.GetUtcNow();
            var n = await db.MorningMessages.Where(m => m.Id == id && m.UserId == me.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.DismissedAt, m => m.DismissedAt ?? now), ct);
            return n == 0 ? Results.NotFound() : Results.NoContent();
        }).RequireAuthorization();
    }
}
