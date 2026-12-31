using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Attention;

/// <summary>ToAccept counts tasks and routines to accept.</summary>
public sealed record AttentionCountDto(int Total, int ToAccept, int Unassigned, int Missed, int Team, int DoesntFit);

/// <summary>GET /api/attention/count: the nav badge, counting what GET /api/attention lists (rules in <see cref="AttentionItems"/>).</summary>
public sealed class AttentionCountModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/attention/count", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = clock.GetUtcNow();
            var toAccept = await AttentionItems.ToAccept(db, me).CountAsync(ct) + await AttentionItems.RoutinesToAccept(db, me).CountAsync(ct);
            var unassigned = await AttentionItems.Unassigned(db, me).CountAsync(ct);
            var missed = await AttentionItems.Missed(db, me, now).CountAsync(ct);
            var team = await AttentionItems.Team(db, me, now).CountAsync(ct);
            var doesntFit = await AttentionItems.DoesntFit(db, me).CountAsync(ct);
            return Results.Ok(new AttentionCountDto(toAccept + unassigned + missed + team + doesntFit, toAccept, unassigned, missed, team, doesntFit));
        }).RequireAuthorization();
}
