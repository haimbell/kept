using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Search;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

/// <summary>
/// One of their tasks found by title. next is the next planned block (start and end) for open work, null when it
/// isn't placed; fromYou when the viewer gave it.
/// </summary>
public sealed record PersonTaskDto(
    Guid TaskId, string Title, WorkStatus Status, Horizon Horizon, bool FromYou,
    DateTimeOffset? NextStart, DateTimeOffset? NextEnd, DateTimeOffset? DeadlineAt, DateTimeOffset? CompletedAt);

/// <summary>
/// GET /api/people/{id}/tasks?q=: find any of someone's tasks by title, any week, with status and where it's placed
/// (Person screen). Uses the global search's ranking, limited to their tasks: from any source, never their private
/// work. Meetings aren't tasks and never match.
/// </summary>
public sealed class PersonTasksModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/people/{id:guid}/tasks", async (Guid id, string? q, int? limit, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            SearchService search, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanSeePersonAsync(db, id, ct))
            {
                return await db.Users.AnyAsync(u => u.Id == id && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound();
            }

            var ids = await search.PersonTasksAsync(me, id, q ?? "", Math.Clamp(limit ?? 20, 1, SearchService.MaxLimit), ct);
            if (ids.Count == 0)
            {
                return Results.Ok(Array.Empty<PersonTaskDto>());
            }

            // Checked again here, so nothing private can come back even if the index lags behind a change.
            var tasks = await db.WorkItems.AsNoTracking().Where(w => ids.Contains(w.Id) && w.OwnerId == id && !w.Private).ToDictionaryAsync(w => w.Id, ct);
            var now = clock.GetUtcNow();
            var openIds = tasks.Values.Where(t => t.Status == WorkStatus.Open).Select(t => t.Id).ToList();
            var next = (await db.ScheduledBlocks.AsNoTracking()
                    .Where(b => b.WorkItemId != null && openIds.Contains(b.WorkItemId.Value) && b.End > now)
                    .Select(b => new { Id = b.WorkItemId!.Value, b.Start, b.End })
                    .ToListAsync(ct))
                .GroupBy(b => b.Id)
                .ToDictionary(g => g.Key, g => g.OrderBy(b => b.Start).First());

            return Results.Ok(ids.Where(tasks.ContainsKey).Select(i =>
            {
                var t = tasks[i];
                var block = next.GetValueOrDefault(i);
                return new PersonTaskDto(t.Id, t.Title, t.Status, t.Horizon, t.CreatedById == me.Id && me.Id != id,
                    block?.Start, block?.End, t.DeadlineAt, t.CompletedAt);
            }).ToList());
        }).RequireAuthorization();
}
