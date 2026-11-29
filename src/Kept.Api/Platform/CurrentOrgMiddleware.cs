using System.Security.Claims;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace Kept.Api.Platform;

/// <summary>
/// Sets <see cref="ICurrentOrg"/> for the request from the signed-in user, so the org query filter applies to
/// every query the request makes. Cookies issued before the org claim existed fall back to one lookup.
/// The org and user also go on the request's log line and on everything logged while it runs.
/// </summary>
public sealed class CurrentOrgMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, CurrentOrg currentOrg, KeptDbContext db, IDiagnosticContext diagnostics, ILogger<CurrentOrgMiddleware> log)
    {
        var principal = context.User;
        if (principal.Identity?.IsAuthenticated == true)
        {
            var orgId = Guid.TryParse(principal.FindFirstValue(KeptClaims.OrgId), out var fromClaim) ? fromClaim : (Guid?)null;
            var userId = Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : (Guid?)null;
            if (orgId is null && userId is { } user)
            {
                orgId = await db.Users.Where(u => u.Id == user).Select(u => (Guid?)u.OrgId).SingleOrDefaultAsync(context.RequestAborted);
            }

            diagnostics.Set("UserId", userId);
            if (orgId is { } org)
            {
                diagnostics.Set("OrgId", org);
                using (log.BeginScope(new Dictionary<string, object?> { ["OrgId"] = org, ["UserId"] = userId }))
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
