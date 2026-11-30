using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Teams;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Routines;

/// <summary>OwnerId: someone you manage (managers); yourself when left out. LeadDays defaults to 3 monthly, 1 weekly.</summary>
public sealed record RoutineRequest(string Title, Cadence Cadence, int EffortMinutes, int? DayOfMonth = null, DayOfWeek? Weekday = null, int? LeadDays = null,
    string? Notes = null, Guid? OwnerId = null)
{
    public RoutineFields Fields => new(Title ?? "", Cadence, DayOfMonth, Weekday, LeadDays ?? RoutineService.DefaultLeadDays(Cadence), EffortMinutes, Notes);
}

/// <summary>Accepting a routine once, optionally with your own estimate for each cycle.</summary>
public sealed record AcceptRoutineRequest(int? EstimateMinutes = null);

/// <summary>
/// /api/routines: work that comes back monthly or weekly with a due day (<see cref="RoutineService"/>).
/// GET lists your own; GET /api/people/{id}/routines a person's, for their manager. POST sets one up for yourself or
/// for someone you manage; PUT edits, POST …/pause and …/resume pause it, DELETE stops it (kept, so past cycles keep
/// their history), all by whoever set it up, the owner's managers or an admin, never the owner of one given to them. The person given one accepts it once (…/accept) or declines it (…/decline).
/// </summary>
public sealed class RoutinesModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/routines").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var mine = await db.Routines.AsNoTracking().Where(r => r.OwnerId == me.Id && r.State != RoutineState.Stopped && r.State != RoutineState.Declined)
                .OrderBy(r => r.CreatedAt).ToListAsync(ct);
            return Results.Ok(await routines.DtosAsync(me, mine, ct));
        });

        app.MapGet("/api/people/{id:guid}/routines", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanSeePersonAsync(db, id, ct))
            {
                return await db.Users.AnyAsync(u => u.Id == id && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound();
            }

            // Declined ones stay, so the manager sees the answer; stopped ones are history.
            var theirs = await db.Routines.AsNoTracking().Where(r => r.OwnerId == id && r.State != RoutineState.Stopped).OrderBy(r => r.CreatedAt).ToListAsync(ct);
            return Results.Ok(await routines.DtosAsync(me, theirs, ct));
        }).RequireAuthorization();

        group.MapPost("/", async (RoutineRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var owner = request.OwnerId ?? me.Id;
            if (!await db.Users.AnyAsync(u => u.Id == owner && u.OrgId == me.OrgId, ct))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["ownerId"] = ["Pick someone in your organisation."] });
            }

            if (!await routines.CanSetUpForAsync(me, owner, ct))
            {
                return Results.Forbid();
            }

            if (RoutineService.Validate(request.Fields) is { Count: > 0 } errors)
            {
                return Results.ValidationProblem(errors);
            }

            var routine = await routines.CreateAsync(me, owner, request.Fields, ct);
            return Results.Created($"/api/routines/{routine.Id}", (await routines.DtosAsync(me, [routine], ct))[0]);
        });

        group.MapPut("/{id:guid}", async (Guid id, RoutineRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var routine = await routines.Visible(me).SingleOrDefaultAsync(r => r.Id == id && r.State != RoutineState.Stopped, ct);
            if (routine is null)
            {
                return Results.NotFound();
            }

            if (!await routines.CanChangeAsync(me, routine, ct))
            {
                return Results.Forbid();
            }

            if (RoutineService.Validate(request.Fields) is { Count: > 0 } errors)
            {
                return Results.ValidationProblem(errors);
            }

            await routines.UpdateAsync(routine, request.Fields, ct);
            return Results.Ok((await routines.DtosAsync(me, [routine], ct))[0]);
        });

        group.MapPost("/{id:guid}/pause", (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
            SetStateAsync(id, RoutineState.Paused, principal, users, db, routines, ct));

        group.MapPost("/{id:guid}/resume", (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
            SetStateAsync(id, RoutineState.Active, principal, users, db, routines, ct));

        group.MapDelete("/{id:guid}", (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
            SetStateAsync(id, RoutineState.Stopped, principal, users, db, routines, ct));

        group.MapPost("/{id:guid}/accept", async (Guid id, AcceptRoutineRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
        {
            if (request.EstimateMinutes is < 1 or > WorkItem.MaxEffortSeconds / 60)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["estimateMinutes"] = ["Effort runs from 1 minute to 7 days."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var routine = await db.Routines.SingleOrDefaultAsync(r => r.Id == id && r.OwnerId == me.Id, ct);
            if (routine is null)
            {
                return Results.NotFound();
            }

            // Once: an accepted, paused or stopped routine isn't asked about again.
            if (routine.State != RoutineState.Proposed)
            {
                return Results.Conflict();
            }

            await routines.AcceptAsync(routine, request.EstimateMinutes, ct);
            return Results.Ok((await routines.DtosAsync(me, [routine], ct))[0]);
        });

        group.MapPost("/{id:guid}/decline", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, RoutineService routines, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var routine = await db.Routines.SingleOrDefaultAsync(r => r.Id == id && r.OwnerId == me.Id, ct);
            if (routine is null)
            {
                return Results.NotFound();
            }

            if (routine.State != RoutineState.Proposed)
            {
                return Results.Conflict();
            }

            await routines.DeclineAsync(routine, ct);
            return Results.NoContent();
        });
    }

    /// <summary>Pause (while it runs or waits to be accepted), resume (a paused one), or stop. Only by whoever set it up.</summary>
    private static async Task<IResult> SetStateAsync(Guid id, RoutineState next, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
        RoutineService routines, CancellationToken ct)
    {
        var me = await Actor.LoadAsync(principal, users, db);
        var routine = await routines.Visible(me).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (routine is null)
        {
            return Results.NotFound();
        }

        if (!await routines.CanChangeAsync(me, routine, ct))
        {
            return Results.Forbid();
        }

        var result = await routines.SetStateAsync(routine, next, ct);
        return result ? Results.Ok((await routines.DtosAsync(me, [routine], ct))[0]) : Results.Conflict();
    }
}
