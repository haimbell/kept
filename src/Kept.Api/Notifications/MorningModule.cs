using Kept.Api.Live;
using System.Security.Claims;
using Kept.Api.Cleanup;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

/// <param name="Cleanup">Open tasks past their deadline now, for the cleanup button ("Cleanup: 9 past their deadline"); 0 when none.</param>
public sealed record MorningDto(Guid Id, DateOnly Date, string Text, bool Changed, int Cleanup = 0);

/// <summary>
/// The morning message on Today: GET /api/morning is today's, until dismissed (204 when there is none);
/// POST /api/morning/{id}/dismiss hides it. It counts the tasks past their deadline for the cleanup button. Made by <see cref="MorningService"/>.
/// </summary>
public sealed class MorningModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/morning", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CleanupService cleanup, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var today = me.Today(clock);
            var message = await db.MorningMessages.AsNoTracking()
                .Where(m => m.UserId == me.Id && m.Date == today && m.DismissedAt == null)
                .Select(m => new MorningDto(m.Id, m.Date, m.Text, m.Changed))
                .SingleOrDefaultAsync(ct);
            // Counted now, not when the message was made: what was settled since no longer counts.
            return message is null ? Results.NoContent()
                : Results.Ok(message with { Cleanup = await cleanup.PastDeadline(me.Id, CleanupService.StartOfToday(me, clock)).CountAsync(ct) });
        }).RequireAuthorization();

        app.MapPost("/api/morning/{id:guid}/dismiss", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, ILiveNotifier live, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var now = clock.GetUtcNow();
            var n = await db.MorningMessages.Where(m => m.Id == id && m.UserId == me.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.DismissedAt, m => m.DismissedAt ?? now), ct);
            if (n > 0) live.Changed(me.OrgId, LiveTopics.Attention, me.Id);
            return n == 0 ? Results.NotFound() : Results.NoContent();
        }).RequireAuthorization();
    }
}
