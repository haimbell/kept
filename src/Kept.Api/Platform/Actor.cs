using System.Security.Claims;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Platform;

/// <summary>The signed-in person: who they are, their org and time zone, and their access roles.</summary>
public sealed record Actor(Guid Id, Guid OrgId, string TimeZoneId, bool IsManager, bool IsAdmin)
{
    public TimeZoneInfo TimeZone => TimeZoneInfo.TryFindSystemTimeZoneById(TimeZoneId, out var zone) ? zone : TimeZoneInfo.Utc;

    public static async Task<Actor> LoadAsync(ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db)
    {
        var id = Guid.Parse(users.GetUserId(principal)!);
        var user = await db.Users.Where(u => u.Id == id).Select(u => new { u.OrgId, u.TimeZone }).SingleAsync();
        return new Actor(
            id,
            user.OrgId,
            user.TimeZone,
            principal.IsInRole(Roles.Manager) || principal.IsInRole(Roles.Admin),
            principal.IsInRole(Roles.Admin));
    }

    /// <summary>Today's date where the person is.</summary>
    public DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZone).DateTime);
}
