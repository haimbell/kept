using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Cleanup;

/// <summary>
/// The morning cleanup (opened from the morning message): GET /api/cleanup settles what Twenty already settled and lists
/// the rest of the person's tasks past their deadline; POST /api/cleanup applies their picks and rebuilds the plan.
/// </summary>
public sealed class CleanupModule : IEndpointModule, IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddScoped<CleanupService>();

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/cleanup", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CleanupService cleanup, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return Results.Ok(await cleanup.ReadAsync(me, ct));
        }).RequireAuthorization();

        app.MapPost("/api/cleanup", async (CleanupRequest request, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, CleanupService cleanup, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return (await cleanup.ApplyAsync(me, request.Answers ?? [], ct)).ToHttp();
        }).RequireAuthorization();
    }
}
