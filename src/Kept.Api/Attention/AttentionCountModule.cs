using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

public sealed record AttentionCountDto(int Total, int ToAccept, int Unassigned, int Missed);

/// <summary>
/// GET /api/attention/count: the nav badge. To accept = open tasks someone else gave you that you haven't
/// committed to; unassigned = open missions in the org; missed = your commitments that passed or were marked missed.
/// The Needs attention screen (its own module) lists the items themselves.
/// </summary>
public sealed class AttentionCountModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/attention/count", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            var toAccept = await db.WorkItems.CountAsync(i => i.OwnerId == me.Id && i.CreatedById != me.Id && i.Status == WorkStatus.Open
                && !db.Commitments.Any(c => c.WorkItemId == i.Id), ct);
            var unassigned = await db.WorkItems.CountAsync(i => i.OwnerId == null && i.Status == WorkStatus.Open, ct);
            var missed = await db.Commitments.CountAsync(c => c.CommittedById == me.Id
                && (c.State == CommitmentState.Missed || (c.State == CommitmentState.Open && c.DueAt < now))
                && db.WorkItems.Any(i => i.Id == c.WorkItemId && i.Status == WorkStatus.Open), ct);
            return Results.Ok(new AttentionCountDto(toAccept + unassigned + missed, toAccept, unassigned, missed));
        }).RequireAuthorization();
}
