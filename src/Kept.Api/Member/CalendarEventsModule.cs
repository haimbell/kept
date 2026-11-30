using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

/// <summary>Whether an all-day event blocks the day: true, false, or null to follow the calendar (only out of office blocks).</summary>
public sealed record BlocksRequest(bool? Blocks);

/// <summary>
/// PUT /api/calendar-events/{id}/blocks: the person says whether one of their own all-day events blocks the day.
/// Sync keeps the answer. Like constants it does not replan on the spot; the next read of the day plans around it.
/// </summary>
public sealed class CalendarEventsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/calendar-events").RequireAuthorization();

        group.MapPut("/{id:guid}/blocks", async (Guid id, BlocksRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var e = await db.CalendarEvents.SingleOrDefaultAsync(x => x.Id == id && x.UserId == me.Id, ct);
            if (e is null)
            {
                return Results.NotFound();
            }

            if (!e.AllDay)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["blocks"] = ["Only an all-day event can be set to block the day or not."] });
            }

            e.Blocks = request.Blocks;
            e.Classify();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}
