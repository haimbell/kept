using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Search;

/// <summary>
/// GET /api/search?q=&amp;type=&amp;limit=: global search (Ctrl/Cmd K) over tasks, goals, policies, people, linked items and
/// plan history, only what the caller may see. POST /api/search/reindex (admin) rebuilds the org's index.
/// </summary>
public sealed class SearchModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/search", async (string? q, string? type, int? limit, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            SearchService search, CancellationToken ct) =>
        {
            Kept.Core.Search.SearchEntity? entity;
            try
            {
                entity = SearchService.ParseType(type);
            }
            catch (ArgumentException)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = ["Use all, tasks, goals, policies, people, tickets or history."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            return Results.Ok(await search.SearchAsync(me, q ?? "", entity, limit ?? 20, ct));
        }).RequireAuthorization();

        app.MapPost("/api/search/reindex", async (SearchIndexer indexer, CancellationToken ct) => Results.Ok(new { indexed = await indexer.ReindexAsync(ct) }))
            .RequireAuthorization(p => p.RequireRole(Roles.Admin));
    }
}
