using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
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
    TimeClass TimeClass,
    Horizon Horizon,
    int Rank,
    bool RankPinned,
    int? EffortSeconds,
    int? ManagerEffortSeconds,
    int? HintEffortSeconds,
    int EffectiveEffortSeconds,
    int MinBlockMinutes,
    bool Splittable,
    Guid? ContextId,
    DateTimeOffset? TargetAt,
    DateTimeOffset? DeadlineAt,
    DateTimeOffset? NotBefore,
    IReadOnlyList<Guid> DependsOn,
    Guid? GoalId,
    Guid? TriggerEventId,
    Guid? ExternalItemId,
    WorkStatus Status,
    IReadOnlyList<string> Tags,
    string? SourceUrl,
    Guid? OwnerId,
    Guid CreatedById,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    UndoDto? Undo = null,
    Attention.DoesntFitDto? DoesntFit = null)
{
    public static TaskDto From(WorkItem i) => new(
        i.Id, i.Title, i.Notes, i.TimeClass, i.Horizon, i.Rank, i.RankPinned, i.EffortSeconds, i.ManagerEffortSeconds, i.HintEffortSeconds,
        i.EffectiveEffortSeconds, i.MinBlockMinutes, i.Splittable, i.ContextId, i.TargetAt, i.DeadlineAt, i.NotBefore, i.DependsOn,
        i.GoalId, i.TriggerEventId, i.ExternalItemId, i.Status, i.Tags, i.SourceUrl, i.OwnerId, i.CreatedById, i.CreatedAt, i.CompletedAt);
}

/// <summary>The fields a person edits. Create and update both take the whole set; omitted values fall back to defaults.</summary>
public sealed record TaskFields(
    string Title,
    string? Notes = null,
    TimeClass? TimeClass = null,
    Horizon? Horizon = null,
    int? Rank = null,
    bool? RankPinned = null,
    int? EffortSeconds = null,
    int? ManagerEffortSeconds = null,
    int? MinBlockMinutes = null,
    bool? Splittable = null,
    Guid? ContextId = null,
    DateTimeOffset? TargetAt = null,
    DateTimeOffset? DeadlineAt = null,
    DateTimeOffset? NotBefore = null,
    Guid[]? DependsOn = null,
    Guid? GoalId = null,
    Guid? ExternalItemId = null,
    string[]? Tags = null,
    string? SourceUrl = null);

/// <summary>
/// PinAt: put the new task on your own calendar at that start, pinned, for its whole effort (Add's "Pin to this time");
/// the rest of the week is planned around it. If that stretch overlaps a meeting, time off or another pinned block the
/// answer is 409 with what it overlaps, unless PinAnyway.
/// PlanNow: plan its owner's week before answering, so the answer can offer Undo and say when work given to
/// someone doesn't fit in time (DoesntFit); otherwise it is placed when the plan is next read.
/// </summary>
public sealed record CreateTaskRequest(
    string Title,
    string? Notes = null,
    TimeClass? TimeClass = null,
    Horizon? Horizon = null,
    int? Rank = null,
    bool? RankPinned = null,
    int? EffortSeconds = null,
    int? ManagerEffortSeconds = null,
    int? MinBlockMinutes = null,
    bool? Splittable = null,
    Guid? ContextId = null,
    DateTimeOffset? TargetAt = null,
    DateTimeOffset? DeadlineAt = null,
    DateTimeOffset? NotBefore = null,
    Guid[]? DependsOn = null,
    Guid? GoalId = null,
    Guid? ExternalItemId = null,
    string[]? Tags = null,
    string? SourceUrl = null,
    bool Unassigned = false,
    Guid? OwnerId = null,
    DateTimeOffset? PinAt = null,
    bool PinAnyway = false,
    bool PlanNow = false)
{
    public TaskFields Fields => new(Title, Notes, TimeClass, Horizon, Rank, RankPinned, EffortSeconds, ManagerEffortSeconds, MinBlockMinutes,
        Splittable, ContextId, TargetAt, DeadlineAt, NotBefore, DependsOn, GoalId, ExternalItemId, Tags, SourceUrl);
}

public sealed record StatusRequest(string Status, string? Reason);

public sealed record PlanEventDto(PlanEventKind Kind, Guid? ActorId, IReadOnlyList<string> Changed, string? Reason, Guid? CauseWorkItemId, DateTimeOffset At);

public static class TaskEndpoints
{
    public static void MapTaskEndpoints(this IEndpointRouteBuilder app)
    {
        var tasks = app.MapGroup("/api/tasks").RequireAuthorization();

        // scope: mine (default), unassigned, or all (managers). status: open (default), done, dropped or all.
        tasks.MapGet("/", async (string? scope, string? status, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var query = db.WorkItems.AsQueryable();
            switch (scope ?? "mine")
            {
                case "mine": query = query.Where(i => i.OwnerId == me.Id); break;
                case "unassigned": query = query.Where(i => i.OwnerId == null); break;
                // Everyone's, except someone else's private work (from their personal account).
                case "all" when me.IsManager: query = query.Where(TaskAccess.NotOthersPrivate(me)); break;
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

            // Enums are stored by name, so order the horizon explicitly rather than alphabetically.
            var items = await query
                .OrderBy(i => i.Horizon == Horizon.Today ? 0 : i.Horizon == Horizon.ThisWeek ? 1 : 2)
                .ThenByDescending(i => i.Rank)
                .ThenBy(i => i.DeadlineAt == null)
                .ThenBy(i => i.DeadlineAt)
                .ThenBy(i => i.CreatedAt)
                .Take(500)
                .ToListAsync();
            return Results.Ok(items.Select(TaskDto.From));
        });

        tasks.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleTaskAsync(db, id);
            return item is null ? Results.NotFound() : Results.Ok(TaskDto.From(item));
        });

        tasks.MapPost("/", async (CreateTaskRequest request, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users,
            PlanningService planning, PlanChangeService changes, Attention.FrameMissService misses, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var errors = await ValidateAsync(request.Fields, db);
            Guid? owner = request.Unassigned ? null : request.OwnerId ?? me.Id;
            if (owner is { } o && o != me.Id)
            {
                if (!me.IsManager)
                {
                    return Results.Forbid();
                }

                if (!await db.Users.AnyAsync(u => u.Id == o && u.OrgId == me.OrgId))
                {
                    errors["ownerId"] = ["Pick someone in your organisation."];
                }
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var item = new WorkItem { OrgId = me.OrgId, OwnerId = owner, CreatedById = me.Id, Title = "" };
            Apply(item, request.Fields);

            ScheduledBlock? pin = null;
            DateOnly pinWeek = default;
            if (request.PinAt is { } pinAt)
            {
                var start = pinAt.ToUniversalTime();
                var minutes = (int)Math.Ceiling(item.EffectiveEffortSeconds / 60.0);
                if (owner != me.Id)
                {
                    errors["pinAt"] = ["Only your own work goes on your calendar."];
                }
                else if (minutes is < 5 or > BlockModule.MaxBlockMinutes)
                {
                    errors["pinAt"] = ["Pin work between 5 minutes and 12 hours long; let Kept place longer work."];
                }
                else if (start < clock.GetUtcNow().AddMinutes(-1))
                {
                    errors["pinAt"] = ["Pick a time from now on."];
                }

                if (errors.Count > 0)
                {
                    return Results.ValidationProblem(errors);
                }

                pinWeek = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, me.TimeZone).DateTime);
                var end = start.AddMinutes(minutes);
                if (!request.PinAnyway)
                {
                    var inputs = await planning.LoadAsync(me.Id, pinWeek, ReplanMode.Week, ct);
                    var overlaps = Overlaps.Find(start, end, inputs, Overlaps.Of(inputs));
                    if (overlaps.Count > 0)
                    {
                        return Results.Conflict(new { overlaps });
                    }
                }

                pin = new ScheduledBlock { OrgId = me.OrgId, UserId = me.Id, WorkItemId = item.Id, Start = start, End = end, Pinned = true };
            }

            var now = clock.GetUtcNow();
            var change = owner is { } planOf && (request.PlanNow || pin is not null)
                ? await changes.BeginAsync(planOf, pin is null ? [now] : [pin.Start], item.Id, added: true, ct: ct)
                : null;
            db.WorkItems.Add(item);
            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = item.Id, ActorId = me.Id, Kind = PlanEventKind.Created });
            if (pin is not null)
            {
                db.ScheduledBlocks.Add(pin);
                db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = item.Id, ActorId = me.Id, Kind = PlanEventKind.Scheduled, Reason = "Placed here by hand." });
            }

            await db.SaveChangesAsync(ct);
            UndoDto? undo = null;
            if (change is not null)
            {
                foreach (var week in change.Weeks)
                {
                    await planning.PlanAsync(change.UserId, week, ReplanMode.Week, ct);
                }

                undo = await changes.CompleteAsync(change, me, ct);
            }

            return Results.Created($"/api/tasks/{item.Id}", TaskDto.From(item) with
            {
                Undo = undo,
                DoesntFit = change is null || owner == me.Id ? null : (await misses.ListAsync(me, ct, item.Id)).FirstOrDefault(),
            });
        });

        tasks.MapPut("/{id:guid}", async (Guid id, TaskFields request, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var errors = await ValidateAsync(request, db, id);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleTaskAsync(db, id);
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
            // Waiting needs a day to check back: the morning cleanup sets it.
            if (!Enum.TryParse<WorkStatus>(request.Status, ignoreCase: true, out var status) || !Enum.IsDefined(status) || status == WorkStatus.Waiting || request.Reason?.Length > 1000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Use open, done or dropped."] });
            }

            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleTaskAsync(db, id);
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
                item.WaitingUntil = null;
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

        // The same rule as POST /api/attention/missions/{id}/claim: room in the window first, then first claim wins.
        tasks.MapPost("/{id:guid}/claim", async (Guid id, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users,
            Planning.PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var result = await Attention.MissionClaim.ClaimAsync(db, planning, me, id, clock, ct);
            return result.Outcome switch
            {
                Attention.ClaimOutcome.NotFound => Results.NotFound(),
                Attention.ClaimOutcome.Taken => Results.Conflict(new { code = "taken" }),
                Attention.ClaimOutcome.NoRoom => Results.Conflict(new { code = "noRoom", fit = result.Fit }),
                _ => Results.Ok(TaskDto.From(await db.WorkItems.AsNoTracking().SingleAsync(i => i.Id == id, ct))),
            };
        });

        tasks.MapGet("/{id:guid}/history", async (Guid id, ClaimsPrincipal principal, KeptDbContext db, UserManager<KeptUser> users) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (await me.FindVisibleTaskAsync(db, id) is null)
            {
                return Results.NotFound();
            }

            var events = await db.PlanEvents.Where(e => e.WorkItemId == id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync();
            return Results.Ok(events.Select(e => new PlanEventDto(e.Kind, e.ActorId, e.Changed, e.Reason, e.CauseWorkItemId, e.At)));
        });
    }

    private static async Task<Dictionary<string, string[]>> ValidateAsync(TaskFields f, KeptDbContext db, Guid? self = null)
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

        if (f.Rank is < WorkItem.MinRank or > WorkItem.MaxRank)
        {
            errors["rank"] = ["Rank runs from 0 (lowest) to 100 (highest)."];
        }

        if (f.EffortSeconds is < 0 or > WorkItem.MaxEffortSeconds)
        {
            errors["effortSeconds"] = ["Effort runs from 0 seconds to 7 days."];
        }

        if (f.ManagerEffortSeconds is < 0 or > WorkItem.MaxEffortSeconds)
        {
            errors["managerEffortSeconds"] = ["Effort runs from 0 seconds to 7 days."];
        }

        if (f.MinBlockMinutes is < 1 or > 1440)
        {
            errors["minBlockMinutes"] = ["The minimum block runs from 1 minute to a day."];
        }

        if (f.TargetAt is { } target && f.DeadlineAt is { } deadline && target > deadline)
        {
            errors["targetAt"] = ["The target can't be after the deadline."];
        }

        if (f.TimeClass == TimeClass.DeadlineBound && f.TargetAt is null && f.DeadlineAt is null)
        {
            errors["timeClass"] = ["Deadline-bound work needs a target or a deadline."];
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

        // References must exist in the caller's organisation (the org query filter scopes these lookups).
        if (f.ContextId is { } context && !await db.Contexts.AnyAsync(c => c.Id == context))
        {
            errors["contextId"] = ["Unknown context."];
        }

        if (f.GoalId is { } goal && !await db.Goals.AnyAsync(g => g.Id == goal))
        {
            errors["goalId"] = ["Unknown goal."];
        }

        if (f.ExternalItemId is { } external && !await db.ExternalItems.AnyAsync(x => x.Id == external))
        {
            errors["externalItemId"] = ["Unknown linked item."];
        }

        if (f.DependsOn is { Length: > 0 } deps)
        {
            var distinct = deps.Distinct().ToList();
            if (distinct.Count > 20 || (self is { } me && distinct.Contains(me))
                || await db.WorkItems.CountAsync(w => distinct.Contains(w.Id)) != distinct.Count)
            {
                errors["dependsOn"] = ["Up to 20 other tasks in your organisation."];
            }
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

        var timeClass = f.TimeClass ?? (f.TargetAt is not null || f.DeadlineAt is not null ? TimeClass.DeadlineBound : TimeClass.Flexible);
        Set("title", item.Title, f.Title.Trim(), v => item.Title = v);
        Set("notes", item.Notes, string.IsNullOrWhiteSpace(f.Notes) ? null : f.Notes.Trim(), v => item.Notes = v);
        Set("timeClass", item.TimeClass, timeClass, v => item.TimeClass = v);
        Set("horizon", item.Horizon, f.Horizon ?? Horizon.ThisWeek, v => item.Horizon = v);
        Set("rank", item.Rank, f.Rank ?? WorkItem.DefaultRank, v => item.Rank = v);
        Set("rankPinned", item.RankPinned, f.RankPinned ?? false, v => item.RankPinned = v);
        Set("effortSeconds", item.EffortSeconds, f.EffortSeconds, v => item.EffortSeconds = v);
        Set("managerEffortSeconds", item.ManagerEffortSeconds, f.ManagerEffortSeconds, v => item.ManagerEffortSeconds = v);
        Set("minBlockMinutes", item.MinBlockMinutes, f.MinBlockMinutes ?? WorkItem.DefaultMinBlockMinutes, v => item.MinBlockMinutes = v);
        Set("splittable", item.Splittable, f.Splittable ?? false, v => item.Splittable = v);
        Set("contextId", item.ContextId, f.ContextId, v => item.ContextId = v);
        // Clients send local offsets; Postgres stores instants in UTC.
        Set("targetAt", item.TargetAt, f.TargetAt?.ToUniversalTime(), v => item.TargetAt = v);
        Set("deadlineAt", item.DeadlineAt, f.DeadlineAt?.ToUniversalTime(), v => item.DeadlineAt = v);
        Set("notBefore", item.NotBefore, f.NotBefore?.ToUniversalTime(), v => item.NotBefore = v);
        Set("goalId", item.GoalId, f.GoalId, v => item.GoalId = v);
        Set("externalItemId", item.ExternalItemId, f.ExternalItemId, v => item.ExternalItemId = v);
        Set("sourceUrl", item.SourceUrl, string.IsNullOrWhiteSpace(f.SourceUrl) ? null : f.SourceUrl, v => item.SourceUrl = v);

        var deps = (f.DependsOn ?? []).Distinct().ToList();
        if (!deps.SequenceEqual(item.DependsOn))
        {
            item.DependsOn = deps;
            changed.Add("dependsOn");
        }

        var tags = (f.Tags ?? []).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!tags.SequenceEqual(item.Tags))
        {
            item.Tags = tags;
            changed.Add("tags");
        }

        return changed;
    }
}

/// <summary>Who may see and change a task.</summary>
public static class TaskAccess
{
    /// <summary>Your own tasks and unassigned ones; managers see everyone's in the org, except someone's private work.</summary>
    public static Task<WorkItem?> FindVisibleTaskAsync(this Actor me, KeptDbContext db, Guid id) => db.WorkItems
        .Where(i => i.Id == id).Where(Visible(me))
        .SingleOrDefaultAsync();

    /// <summary>
    /// Who sees a task: its owner; anyone while it is unassigned; managers everyone's. A private task (from its owner's
    /// personal account) only its owner, for managers and admins too.
    /// </summary>
    public static System.Linq.Expressions.Expression<Func<WorkItem, bool>> Visible(Actor me) =>
        i => (me.IsManager || i.OwnerId == me.Id || i.OwnerId == null) && (!i.Private || i.OwnerId == me.Id);

    /// <summary>Leaves out someone else's private work.</summary>
    public static System.Linq.Expressions.Expression<Func<WorkItem, bool>> NotOthersPrivate(Actor me) => i => !i.Private || i.OwnerId == me.Id;

    public static bool CanEdit(this Actor me, WorkItem item) =>
        (!item.Private || item.OwnerId == me.Id)
        && (me.IsManager || item.OwnerId == me.Id || (item.OwnerId == null && item.CreatedById == me.Id));
}

public sealed class TaskModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) => app.MapTaskEndpoints();
}
