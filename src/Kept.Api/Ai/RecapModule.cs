using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Ai;

/// <summary>
/// POST /api/tasks/{id}/recap: a short brief on one mission, built now from live sources, shown with the time it was
/// built and never stored. 409 when no provider is set up (check GET /api/ai/status first), 429 over budget.
/// </summary>
public sealed class RecapModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/tasks/{id:guid}/recap", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            AiFeaturesService features, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var (error, recap) = await features.RecapAsync(me, id, ct);
            return recap is null ? AiFeaturesService.ToResult(error) : Results.Ok(recap);
        }).RequireAuthorization();
}
