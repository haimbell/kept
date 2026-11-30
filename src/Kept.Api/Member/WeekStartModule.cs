using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

/// <param name="Mine">The day you chose; null: the organisation's.</param>
/// <param name="Organisation">The day an admin chose for the organisation; null: the first day of the company week.</param>
/// <param name="OrganisationDefault">The company week's first working day: the organisation's day while no admin picked one.</param>
/// <param name="OrganisationInUse">The organisation's week start as it applies (<see cref="Organisation"/> or the default).</param>
/// <param name="InUse">Your week start as it applies.</param>
public sealed record WeekStartDto(DayOfWeek? Mine, DayOfWeek? Organisation, DayOfWeek OrganisationDefault, DayOfWeek OrganisationInUse, DayOfWeek InUse);

/// <param name="Day">Null: go back to the default.</param>
public sealed record WeekStartRequest(DayOfWeek? Day);

/// <summary>
/// The day weeks start on, at two levels: the organisation's (admins; the default for everyone) and your own, for
/// someone working remotely where the week starts on another day. GET/PUT /api/week-start and PUT /api/admin/week-start.
/// </summary>
public sealed class WeekStartModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/week-start", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            return Results.Ok(await DtoAsync(db, me, ct));
        }).RequireAuthorization();

        app.MapPut("/api/week-start", async (WeekStartRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            if (request.Day is { } day && !Enum.IsDefined(day))
            {
                return Invalid();
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var user = await db.Users.SingleAsync(u => u.Id == me.Id, ct);
            user.WeekStartsOn = request.Day;
            await db.SaveChangesAsync(ct);
            // This week now runs on other days: plan it so Today shows the new week straight away.
            await planning.PlanAsync(me.Id, me.Today(clock), ct: ct);
            return Results.Ok(await DtoAsync(db, me, ct));
        }).RequireAuthorization();

        app.MapPut("/api/admin/week-start", async (WeekStartRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            if (request.Day is { } day && !Enum.IsDefined(day))
            {
                return Invalid();
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var org = await db.Organisations.SingleAsync(o => o.Id == me.OrgId, ct);
            org.WeekStartsOn = request.Day;
            await db.SaveChangesAsync(ct);
            return Results.Ok(await DtoAsync(db, me, ct));
        }).RequireAuthorization(p => p.RequireRole(Roles.Admin));
    }

    private static IResult Invalid() => Results.ValidationProblem(new Dictionary<string, string[]> { ["day"] = ["A weekday, or null for the default."] });

    private static async Task<WeekStartDto> DtoAsync(KeptDbContext db, Actor me, CancellationToken ct)
    {
        var mine = await db.Users.AsNoTracking().Where(u => u.Id == me.Id).Select(u => u.WeekStartsOn).SingleAsync(ct);
        var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == me.OrgId, ct);
        return new WeekStartDto(mine, org.WeekStartsOn, org.FirstWorkingDay(), org.FirstDay(), mine ?? org.FirstDay());
    }
}
