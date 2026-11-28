using System.Security.Claims;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Platform;

/// <summary>
/// Sets <see cref="ICurrentOrg"/> for the request from the signed-in user, so the org query filter applies to
/// every query the request makes. Cookies issued before the org claim existed fall back to one lookup.
/// </summary>
public sealed class CurrentOrgMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, CurrentOrg currentOrg, KeptDbContext db)
    {
        var principal = context.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            var orgId = Guid.TryParse(principal.FindFirstValue(KeptClaims.OrgId), out var fromClaim) ? fromClaim : (Guid?)null;
            if (orgId is null && Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                orgId = await db.Users.Where(u => u.Id == userId).Select(u => (Guid?)u.OrgId).SingleOrDefaultAsync(context.RequestAborted);
            }

            if (orgId is { } org)
            {
                using (currentOrg.Use(org))
                {
                    await next(context);
                }

                return;
            }
        }

        await next(context);
    }
}
