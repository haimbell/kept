using Kept.Api.Live;
using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

/// <summary>One of your recurring responsibilities, with what it is for (note) and where it lives (link).</summary>
public sealed record RecurringDto(Guid Id, string Title, Cadence Cadence, int MinMinutes, int TargetMinutes, int MaxMinutes, string? Note, string? Link);

/// <summary>
/// /api/recurring: the signed-in person's own recurring work (owner only). PUT /{id}/details sets its note and link;
/// DELETE /{id} stops it (it is kept inactive, so past blocks keep their title; the next plan no longer reserves it).
/// The budget itself is set in setup ("Your week").
/// </summary>
public sealed class RecurringModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/recurring").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var mine = await db.RecurringWork.AsNoTracking().Where(r => r.OwnerId == me.Id && r.Active).OrderBy(r => r.CreatedAt).ToListAsync(ct);
            return Results.Ok(mine.Select(Dto).ToList());
        });

        group.MapPut("/{id:guid}/details", async (Guid id, ItemDetailsRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            if (ItemDetails.Validate(request) is { Count: > 0 } errors)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var row = await db.RecurringWork.SingleOrDefaultAsync(r => r.Id == id && r.OwnerId == me.Id && r.Active, ct);
            if (row is null)
            {
                return Results.NotFound();
            }

            (row.Note, row.Link) = ItemDetails.Clean(request);
            await db.SaveChangesAsync(ct);
            return Results.Ok(Dto(row));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, ILiveNotifier live, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var stopped = await db.RecurringWork.Where(r => r.Id == id && r.OwnerId == me.Id && r.Active).ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, false), ct);
            if (stopped > 0) live.Changed(me.OrgId, LiveTopics.Plan, me.Id);
            return stopped == 0 ? Results.NotFound() : Results.NoContent();
        });
    }

    internal static RecurringDto Dto(RecurringWork r) => new(r.Id, r.Title, r.Cadence, r.MinMinutes, r.TargetMinutes, r.MaxMinutes, r.Note, r.Link);
}
