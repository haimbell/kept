using System.Security.Claims;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tasks;

public sealed record TaskDto(
    Guid Id,
    string Title,
    string? Notes,
    int Priority,
    int EffortSeconds,
    DateTimeOffset? DueAt,
    string Status,
    IReadOnlyList<string> Tags,
    string? SourceUrl,
    Guid? OwnerId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt)
{
    public static TaskDto From(WorkItem i) => new(
        i.Id, i.Title, i.Notes, i.Priority, i.EffortSeconds, i.DueAt, i.Status.ToString().ToLowerInvariant(),
        i.Tags, i.SourceUrl, i.OwnerId, i.CreatedAt, i.CompletedAt);
}

/// <summary>The fields a person edits. Create and update both take the whole set.</summary>
public sealed record TaskFields(string Title, string? Notes, int? Priority, int? EffortSeconds, DateTimeOffset? DueAt, string[]? Tags, string? SourceUrl);

public sealed record CreateTaskRequest(string Title, string? Notes, int? Priority, int? EffortSeconds, DateTimeOffset? DueAt, string[]? Tags, string? SourceUrl, bool Unassigned)
{
    public TaskFields Fields => new(Title, Notes, Priority, EffortSeconds, DueAt, Tags, SourceUrl);
}

public sealed record StatusRequest(string Status, string? Reason);

public sealed record PlanEventDto(string Kind, Guid? ActorId, IReadOnlyList<string> Changed, string? Reason, DateTimeOffset At);

public static class TaskEndpoints
{
    public static void MapTaskEndpoints(this IEndpointRouteBuilder app)
    {
        var tasks = app.MapGroup("/api/tasks").RequireAuthorization();

        // scope: mine (default), unassigned, or all (managers). status: open (default), done, dropped or all.
        tasks.MapGet("/", async (string? scope, string? status, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var query = db.WorkItems.Where(i => i.OrgId == me.OrgId);
            switch (scope ?? "mine")
            {
                case "mine": query = query.Where(i => i.OwnerId == me.Id); break;
                case "unassigned": query = query.Where(i => i.OwnerId == null); break;
                case "all" when me.IsManager: break;
                case "all": return Results.Forbid();
                default: return Results.ValidationProblem(new Dictionary<string, string[]> { ["scope"] = ["Use mine, unassigned or all."] });
            }

            if ((status ?? "open") != "all")
            {
                if (!Enum.TryParse<WorkStatus>(status ?? "open", ignoreCase: true, out var wanted))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Use open, done, dropped or all."] });
                }

                query = query.Where(i => i.Status == wanted);
            }

            var items = await query
                .OrderByDescending(i => i.Priority)
                .ThenBy(i => i.DueAt == null)
                .ThenBy(i => i.DueAt)
                .ThenBy(i => i.CreatedAt)
                .Take(500)
                .ToListAsync();
            return Results.Ok(items.Select(TaskDto.From));
        });

        tasks.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleAsync(db, id);
            return item is null ? Results.NotFound() : Results.Ok(TaskDto.From(item));
        });

        tasks.MapPost("/", async (CreateTaskRequest request, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var errors = Validate(request.Fields);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = new WorkItem
            {
                OrgId = me.OrgId,
                OwnerId = request.Unassigned ? null : me.Id,
                CreatedById = me.Id,
                Title = "",
            };
            Apply(item, request.Fields);
            db.WorkItems.Add(item);
            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = item.Id, ActorId = me.Id, Kind = PlanEventKind.Created });
            await db.SaveChangesAsync();
            return Results.Created($"/api/tasks/{item.Id}", TaskDto.From(item));
        });

        tasks.MapPut("/{id:guid}", async (Guid id, TaskFields request, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var errors = Validate(request);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleAsync(db, id);
            if (item is null)
            {
                return Results.NotFound();
            }

            if (!me.CanEdit(item))
            {
                return Results.Forbid();
            }

            var changed = Apply(item, request);
            if (changed.Count > 0)
            {
                item.UpdatedAt = DateTimeOffset.UtcNow;
                db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = item.Id, ActorId = me.Id, Kind = PlanEventKind.Updated, Changed = changed });
                await db.SaveChangesAsync();
            }

            return Results.Ok(TaskDto.From(item));
        });

        // One tap: done, back to open, or dropped.
        tasks.MapPost("/{id:guid}/status", async (Guid id, StatusRequest request, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            if (!Enum.TryParse<WorkStatus>(request.Status, ignoreCase: true, out var status) || request.Reason?.Length > 1000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Use open, done or dropped."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleAsync(db, id);
            if (item is null)
            {
                return Results.NotFound();
            }

            if (!me.CanEdit(item))
            {
                return Results.Forbid();
            }

            if (item.Status != status)
            {
                item.Status = status;
                item.CompletedAt = status == WorkStatus.Done ? DateTimeOffset.UtcNow : null;
                item.UpdatedAt = DateTimeOffset.UtcNow;
                var kind = status switch
                {
                    WorkStatus.Done => PlanEventKind.Completed,
                    WorkStatus.Dropped => PlanEventKind.Dropped,
                    _ => PlanEventKind.Reopened,
                };
                db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = item.Id, ActorId = me.Id, Kind = kind, Reason = request.Reason?.Trim() });
                await db.SaveChangesAsync();
            }

            return Results.Ok(TaskDto.From(item));
        });

        // First to claim gets it. Capacity checks join when the scheduler lands.
        tasks.MapPost("/{id:guid}/claim", async (Guid id, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var now = DateTimeOffset.UtcNow;
            var claimed = await db.WorkItems
                .Where(i => i.Id == id && i.OrgId == me.OrgId && i.OwnerId == null && i.Status == WorkStatus.Open)
                .ExecuteUpdateAsync(set => set.SetProperty(i => i.OwnerId, me.Id).SetProperty(i => i.UpdatedAt, now));
            if (claimed == 0)
            {
                return await db.WorkItems.AnyAsync(i => i.Id == id && i.OrgId == me.OrgId) ? Results.Conflict() : Results.NotFound();
            }

            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, ActorId = me.Id, Kind = PlanEventKind.Claimed });
            await db.SaveChangesAsync();
            return Results.Ok(TaskDto.From(await db.WorkItems.AsNoTracking().SingleAsync(i => i.Id == id)));
        });

        tasks.MapGet("/{id:guid}/history", async (Guid id, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (await me.FindVisibleAsync(db, id) is null)
            {
                return Results.NotFound();
            }

            var events = await db.PlanEvents.Where(e => e.WorkItemId == id).OrderBy(e => e.At).ToListAsync();
            return Results.Ok(events.Select(e => new PlanEventDto(e.Kind.ToString().ToLowerInvariant(), e.ActorId, e.Changed, e.Reason, e.At)));
        });
    }

    private static Dictionary<string, string[]> Validate(TaskFields f)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(f.Title) || f.Title.Trim().Length > 300)
        {
            errors["title"] = ["Give it a title of up to 300 characters."];
        }

        if (f.Notes?.Length > 10_000)
        {
            errors["notes"] = ["Notes can be up to 10,000 characters."];
        }

        if (f.Priority is < WorkItem.MinPriority or > WorkItem.MaxPriority)
        {
            errors["priority"] = ["Priority runs from 1 (lowest) to 10 (highest)."];
        }

        if (f.EffortSeconds is < 0 or > WorkItem.MaxEffortSeconds)
        {
            errors["effortSeconds"] = ["Effort runs from 0 seconds to 7 days."];
        }

        if (f.Tags is { } tags && (tags.Length > 20 || tags.Any(t => string.IsNullOrWhiteSpace(t) || t.Trim().Length > 40)))
        {
            errors["tags"] = ["Up to 20 tags of up to 40 characters."];
        }

        if (!string.IsNullOrEmpty(f.SourceUrl)
            && (f.SourceUrl.Length > 2000 || !Uri.TryCreate(f.SourceUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
        {
            errors["sourceUrl"] = ["Use an http or https link."];
        }

        return errors;
    }

    /// <summary>Copies the fields onto the item and returns the names of the ones that changed.</summary>
    private static List<string> Apply(WorkItem item, TaskFields f)
    {
        var changed = new List<string>();
        void Set<T>(string name, T current, T next, Action<T> assign)
        {
            if (!EqualityComparer<T>.Default.Equals(current, next))
            {
                assign(next);
                changed.Add(name);
            }
        }

        Set("title", item.Title, f.Title.Trim(), v => item.Title = v);
        Set("notes", item.Notes, string.IsNullOrWhiteSpace(f.Notes) ? null : f.Notes.Trim(), v => item.Notes = v);
        Set("priority", item.Priority, f.Priority ?? 5, v => item.Priority = v);
        Set("effortSeconds", item.EffortSeconds, f.EffortSeconds ?? 0, v => item.EffortSeconds = v);
        Set("dueAt", item.DueAt, f.DueAt, v => item.DueAt = v);
        Set("sourceUrl", item.SourceUrl, string.IsNullOrWhiteSpace(f.SourceUrl) ? null : f.SourceUrl, v => item.SourceUrl = v);
        var tags = (f.Tags ?? []).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!tags.SequenceEqual(item.Tags))
        {
            item.Tags = tags;
            changed.Add("tags");
        }

        return changed;
    }
}

/// <summary>The signed-in person and what they may do with work items.</summary>
internal sealed record Actor(Guid Id, Guid OrgId, bool IsManager)
{
    public static async Task<Actor> LoadAsync(ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db)
    {
        var id = Guid.Parse(users.GetUserId(principal)!);
        var orgId = await db.Users.Where(u => u.Id == id).Select(u => u.OrgId).SingleAsync();
        return new Actor(id, orgId, principal.IsInRole(Roles.Manager) || principal.IsInRole(Roles.Admin));
    }

    /// <summary>Your own items and unassigned ones; managers see everyone's in the org.</summary>
    public Task<WorkItem?> FindVisibleAsync(KeptDbContext db, Guid id) => db.WorkItems
        .Where(i => i.Id == id && i.OrgId == OrgId && (IsManager || i.OwnerId == Id || i.OwnerId == null))
        .SingleOrDefaultAsync();

    public bool CanEdit(WorkItem item) => IsManager || item.OwnerId == Id || (item.OwnerId == null && item.CreatedById == Id);
}
