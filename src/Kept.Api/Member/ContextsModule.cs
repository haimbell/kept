using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

/// <summary>A context with the org's switch cost and, when set, your own.</summary>
public sealed record ContextDto(Guid Id, string Name, int SwitchCostMinutes, int? MySwitchCostMinutes);

public sealed record ContextOverrideRequest(int? SwitchCostMinutes);

/// <summary>GET /api/contexts (read); PUT /api/contexts/{id}/mine sets or clears your own switch cost for one.</summary>
public sealed class ContextsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/contexts", async (ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var mine = await db.UserContextSettings.AsNoTracking().Where(s => s.UserId == me.Id).ToDictionaryAsync(s => s.ContextId, s => s.SwitchCostMinutes, ct);
            var contexts = await db.Contexts.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
            return Results.Ok(contexts.Select(c => new ContextDto(c.Id, c.Name, c.SwitchCostMinutes, mine.TryGetValue(c.Id, out var m) ? m : null)));
        }).RequireAuthorization();

        app.MapPut("/api/contexts/{id:guid}/mine", async (Guid id, ContextOverrideRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, CancellationToken ct) =>
        {
            if (request.SwitchCostMinutes is < 0 or > 120)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["switchCostMinutes"] = ["From 0 to 120 minutes, or empty for the org's default."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var context = await db.Contexts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (context is null)
            {
                return Results.NotFound();
            }

            var setting = await db.UserContextSettings.SingleOrDefaultAsync(s => s.UserId == me.Id && s.ContextId == id, ct);
            if (request.SwitchCostMinutes is not { } minutes)
            {
                if (setting is not null)
                {
                    db.UserContextSettings.Remove(setting);
                }
            }
            else if (setting is null)
            {
                db.UserContextSettings.Add(new UserContextSetting { OrgId = me.OrgId, UserId = me.Id, ContextId = id, SwitchCostMinutes = minutes });
            }
            else
            {
                setting.SwitchCostMinutes = minutes;
            }

            await db.SaveChangesAsync(ct);
            return Results.Ok(new ContextDto(context.Id, context.Name, context.SwitchCostMinutes, request.SwitchCostMinutes));
        }).RequireAuthorization();
    }
}
