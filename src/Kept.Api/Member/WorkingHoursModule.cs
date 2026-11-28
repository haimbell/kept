using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.People;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

public sealed record WorkingPeriodDto(DayOfWeek Day, TimeOnly Start, TimeOnly End);

/// <summary>isDefault: nothing saved yet, these are the org's business hours (or Monday to Friday, 9 to 17).</summary>
public sealed record WorkingHoursDto(IReadOnlyList<WorkingPeriodDto> Periods, bool IsDefault);

public sealed record WorkingHoursRequest(WorkingPeriodDto[] Periods);

/// <summary>/api/working-hours: your own weekly working schedule. The plan and the response clock run on it.</summary>
public sealed class WorkingHoursModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/working-hours", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var saved = await db.WorkingHours.AsNoTracking().Where(h => h.UserId == me.Id).Select(h => h.Periods).SingleOrDefaultAsync(ct);
            if (saved is not null)
            {
                return Results.Ok(new WorkingHoursDto(Dtos(saved), false));
            }

            var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == me.OrgId, ct);
            return Results.Ok(new WorkingHoursDto(Dtos(org.BusinessHours.Count > 0 ? org.BusinessHours : WorkingPeriod.DefaultWeek()), true));
        }).RequireAuthorization();

        app.MapPut("/api/working-hours", async (WorkingHoursRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var periods = request.Periods ?? [];
            if (periods.Length > 21 || periods.Any(p => !Enum.IsDefined(p.Day) || p.End <= p.Start))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["periods"] = ["Up to 21 periods, each ending after it starts."] });
            }

            var overlapping = periods.GroupBy(p => p.Day).Any(g =>
                g.OrderBy(p => p.Start).Zip(g.OrderBy(p => p.Start).Skip(1)).Any(pair => pair.Second.Start < pair.First.End));
            if (overlapping)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["periods"] = ["Periods on the same day can't overlap."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var hours = await db.WorkingHours.SingleOrDefaultAsync(h => h.UserId == me.Id, ct);
            if (hours is null)
            {
                hours = new WorkingHours { OrgId = me.OrgId, UserId = me.Id };
                db.WorkingHours.Add(hours);
            }

            hours.Periods = [.. periods.OrderBy(p => (int)p.Day).ThenBy(p => p.Start).Select(p => new WorkingPeriod { Day = p.Day, Start = p.Start, End = p.End })];
            hours.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new WorkingHoursDto(Dtos(hours.Periods), false));
        }).RequireAuthorization();
    }

    private static List<WorkingPeriodDto> Dtos(IEnumerable<WorkingPeriod> periods) => [.. periods.Select(p => new WorkingPeriodDto(p.Day, p.Start, p.End))];
}
