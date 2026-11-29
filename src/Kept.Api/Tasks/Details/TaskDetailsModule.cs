using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Tasks.Details;

/// <summary>The live readers, one per source, and the details service.</summary>
public sealed class TaskDetailsServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddScoped<ISourceDetails, GmailDetails>();
        services.AddScoped<ISourceDetails, SlackDetails>();
        services.AddScoped<ISourceDetails, GitHubDetails>();
        services.AddScoped<ISourceDetails, ConfluenceDetails>();
        services.AddScoped<ISourceDetails, TwentyDetails>();
        services.AddScoped<TaskDetailsService>();
    }
}

/// <summary>
/// GET /api/tasks/{id}/details: what the task's sources say, read live with the owner's own connections. Only the
/// owner may read it (403 for anyone else who can see the task): it is their mail, their Slack, their GitHub.
/// </summary>
public sealed class TaskDetailsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/tasks/{id:guid}/details", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TaskDetailsService details, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleTaskAsync(db, id);
            if (item is null)
            {
                return Results.NotFound();
            }

            return await details.ReadAsync(me, item, ct) is { } dto ? Results.Ok(dto) : Results.Forbid();
        }).RequireAuthorization();
    }
}
