using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Sources;
using Kept.Api.Tasks;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Member;

public sealed record CommitmentRefDto(Guid Id, DateTimeOffset DueAt, int EstimateSeconds, CommitmentState State);

/// <summary>
/// Why the block is where it is. rule: deadline (earliest slot that fits the minimum block before the target),
/// pinned (placed by hand), notBefore (waiting until a time), rank (by horizon and rank). pushed: the person's
/// other work this task moved, and where to.
/// </summary>
public sealed record WhyDto(string Rule, PlanEventKind? LastKind, string? CauseTitle, IReadOnlyList<PushedDto> Pushed);

public sealed record PushedDto(Guid TaskId, string Title, PlanEventKind Kind, IReadOnlyList<SpanDto> After);

/// <summary>One line of a task's history. actor: null when Kept did it. reasonCode/reason: what the person said.</summary>
public sealed record HistoryDto(PlanEventKind Kind, DateTimeOffset At, string? Actor, bool ByMe, IReadOnlyList<string> Changed, string? ReasonCode, string? Reason,
    string? CauseTitle, IReadOnlyList<SpanDto> After);

public sealed record TaskPanelDto(
    Guid Id, string Title, string? Notes, WorkStatus Status, TimeClass TimeClass, Horizon Horizon, int Rank, IReadOnlyList<string> Tags,
    IReadOnlyList<SourceDto> Sources, TriggerRefDto? Trigger, PolicyRefDto? Policy,
    DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, DateTimeOffset? WindowEnd, CommitmentRefDto? Commitment,
    int? EffortSeconds, int? ManagerEffortSeconds, int? HintEffortSeconds, int EffectiveEffortSeconds, int RemainingMinutes,
    int MinBlockMinutes, bool Splittable, string? Context, IReadOnlyList<SpanDto> Planned, WhyDto? Why, IReadOnlyList<HistoryDto> History,
    DateTimeOffset? StartedAt, bool Mine, bool CanEdit, bool RecapAvailable,
    Kept.Api.Tasks.Details.TaskClientDto? Client = null, IReadOnlyList<Kept.Api.Tasks.Details.TaskLinkDto>? Links = null,
    IReadOnlyList<Kept.Api.Tasks.Details.TaskPersonDto>? People = null, bool DetailsAvailable = false, bool Waiting = false,
    bool CanDismiss = false, string Origin = "app", DateTimeOffset? CreatedAt = null, string? CreatedBy = null,
    IReadOnlyList<AgentSessionDto>? Agents = null);

/// <summary>A coding agent's run on the task: working, idle (not heard from lately) or finished (the person's review).</summary>
public sealed record AgentSessionDto(
    Guid Id, string Repo, string Branch, string? Thread, string? Client, Kept.Core.Agents.AgentSessionState State,
    DateTimeOffset StartedAt, DateTimeOffset LastSeenAt, DateTimeOffset? FinishedAt, string? Summary, string? PullRequestUrl);

/// <summary>The task's notes: what it's about. Empty clears them.</summary>
public sealed record NotesRequest(string? Notes);

public sealed record MoveRequest(DateTimeOffset Start, int? Minutes = null, string? ReasonCode = null, string? Note = null);

public sealed record MoveResultDto(bool PastWindow, DateTimeOffset? WindowEnd, SpanDto Placed, UndoDto? Undo = null);

public sealed record TagsRequest(string[] Tags);

/// <summary>
/// The task panel and its one-tap actions: GET /api/tasks/{id}/panel, POST .../start, .../done, .../not-done,
/// .../move, PUT .../tags, PUT .../notes. Moving inside the window needs no reason; past it a reason is required, the move is
/// logged as MovedPastWindow and the manager sees it on Needs attention.
/// </summary>
public sealed class TaskActionsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var tasks = app.MapGroup("/api/tasks/{id:guid}").RequireAuthorization();

        tasks.MapGet("/panel", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, Kept.Api.Tasks.Details.TaskDetailsService details,
            TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await me.FindVisibleTaskAsync(db, id);
            if (item is null)
            {
                return Results.NotFound();
            }

            // Client, links and people come from what Kept keeps; the live "What" is GET .../details.
            var extras = await details.ExtrasAsync(me, item, ct);
            return Results.Ok(await PanelAsync(me, item, db, clock.GetUtcNow(), ct) with
            {
                Client = extras.Client, Links = extras.Links, People = extras.People, DetailsAvailable = extras.DetailsAvailable,
                CanDismiss = await Intake.IntakeRulesModule.DismissableSignalAsync(db, me, item, ct) is not null,
            });
        });

        tasks.MapPost("/start", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var result = await TaskActions.StartAsync(me, id, db, clock.GetUtcNow(), ct);
            return result.Ok ? Results.Ok(new { startedAt = result.Value }) : result.ToHttp();
        });

        tasks.MapPost("/done", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var result = await TaskActions.DoneAsync(me, id, db, planning, clock, ct);
            return result.Ok ? Results.Ok(TaskDto.From(result.Value!)) : result.ToHttp();
        });

        // "Not done" at its slot: the time it had doesn't count as worked, and it goes back into the plan after that slot.
        tasks.MapPost("/not-done", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var result = await TaskActions.NotDoneAsync(me, id, db, planning, clock, ct);
            return result.Ok ? Results.Ok(TaskDto.From(result.Value!)) : result.ToHttp();
        });

        tasks.MapPost("/move", async (Guid id, MoveRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, PlanChangeService changes, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var change = await changes.BeginAsync(me.Id, [clock.GetUtcNow(), request.Start], id, ct: ct);
            var result = await TaskActions.MoveAsync(me, id, request, db, planning, clock, ct);
            return (result.Ok ? result with { Value = result.Value! with { Undo = await changes.CompleteAsync(change, me, ct) } } : result).ToHttp();
        });

        tasks.MapPut("/tags", async (Guid id, TagsRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var tags = (request.Tags ?? []).Select(t => t?.Trim() ?? "").ToList();
            if (tags.Count > 20 || tags.Any(t => t.Length is 0 or > 40))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["tags"] = ["Up to 20 tags of up to 40 characters."] });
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

            var next = tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!next.SequenceEqual(item.Tags))
            {
                item.Tags = next;
                item.UpdatedAt = clock.GetUtcNow();
                db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = item.OwnerId, ActorId = me.Id, Kind = PlanEventKind.Updated, Changed = ["tags"], At = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new { tags = item.Tags });
        });

        // "Add a line" on a task that came with no context.
        tasks.MapPut("/notes", async (Guid id, NotesRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
            if (notes?.Length > 4000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["notes"] = ["Up to 4000 characters."] });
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

            if (notes != item.Notes)
            {
                item.Notes = notes;
                item.UpdatedAt = clock.GetUtcNow();
                db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = item.OwnerId, ActorId = me.Id, Kind = PlanEventKind.Updated, Changed = ["notes"], At = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct);
            }

            return Results.Ok(new { notes = item.Notes });
        });
    }

    private static readonly PlanEventKind[] SchedulerKinds = [PlanEventKind.Scheduled, PlanEventKind.Moved, PlanEventKind.Split, PlanEventKind.Shrunk, PlanEventKind.MovedPastWindow];

    internal static async Task<TaskPanelDto> PanelAsync(Actor me, WorkItem item, KeptDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var id = item.Id;
        var (triggers, policies) = await MemberWork.PoliciesAsync(db, [item], ct);
        var commitment = await db.Commitments.AsNoTracking().Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        var context = item.ContextId is { } cid ? await db.Contexts.AsNoTracking().Where(c => c.Id == cid).Select(c => c.Name).SingleOrDefaultAsync(ct) : null;
        // Whose plan it is: the owner's, so a manager reading someone's task sees their timer and what it pushed.
        var whose = item.OwnerId ?? me.Id;
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == id && b.End > now).OrderBy(b => b.Start).ToListAsync(ct);
        var started = await db.TimeEntries.AsNoTracking().Where(e => e.WorkItemId == id && e.UserId == whose && e.End == null).Select(e => (DateTimeOffset?)e.Start).FirstOrDefaultAsync(ct);
        var events = await db.PlanEvents.AsNoTracking().Where(e => e.WorkItemId == id).OrderBy(e => e.At).ThenBy(e => e.Id).Take(200).ToListAsync(ct);
        // Agents' runs still going, or finished in the last week (waiting for review).
        var weekAgo = now.AddDays(-7);
        var agents = await db.AgentSessions.AsNoTracking().Where(s => s.WorkItemId == id && (s.FinishedAt == null || s.FinishedAt > weekAgo))
            .OrderBy(s => s.StartedAt).Take(10).ToListAsync(ct);
        var pushed = await db.PlanEvents.AsNoTracking()
            .Where(e => e.CauseWorkItemId == id && e.UserId == whose && e.WorkItemId != null && e.At > now.AddDays(-7))
            .OrderByDescending(e => e.At).Take(20).ToListAsync(ct);

        var titleIds = pushed.Select(e => e.WorkItemId!.Value).Concat(events.Where(e => e.CauseWorkItemId != null).Select(e => e.CauseWorkItemId!.Value)).Distinct().ToList();
        // Only titles the caller may see: their own work and unassigned work, or anything for a manager.
        var titles = await db.WorkItems.AsNoTracking().Where(w => titleIds.Contains(w.Id)).Where(TaskAccess.Visible(me))
            .ToDictionaryAsync(w => w.Id, w => w.Title, ct);
        var actorIds = events.Where(e => e.ActorId != null).Select(e => e.ActorId!.Value).Append(item.CreatedById).Distinct().ToList();
        var actors = await db.Users.AsNoTracking().Where(u => actorIds.Contains(u.Id) && u.OrgId == me.OrgId).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var external = item.ExternalItemId is { } x ? await db.ExternalItems.AsNoTracking().SingleOrDefaultAsync(e => e.Id == x, ct) : null;
        var recap = await db.AiProviders.AsNoTracking().AnyAsync(p => p.Enabled && p.KeyStatus != Kept.Core.Ai.AiKeyStatus.Rejected, ct);

        var sources = new List<SourceDto>();
        if (external is not null)
        {
            sources.Add(new SourceDto(external.Provider, external.ExternalId, external.Url));
        }

        if (item.TriggerEventId is { } tid && triggers.TryGetValue(tid, out var trigger))
        {
            sources.Add(new SourceDto(TriggerSources.ChipKind(trigger.Source), trigger.Summary, trigger.Url));
        }

        if (item.RecurringWorkId is not null || item.RoutineId is not null)
        {
            sources.Add(new SourceDto("recurring", null, null));
        }

        if (item.SourceUrl is { } url)
        {
            sources.Add(new SourceDto("link", Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null, url));
        }

        if (item.CreatedById != me.Id && actors.TryGetValue(item.CreatedById, out var from))
        {
            sources.Add(new SourceDto("person", from, null));
        }

        ConnectionPrivacy.Label(sources, (await ConnectionPrivacy.TaskLabelsAsync(db, [id], ct)).GetValueOrDefault(id));

        var last = events.LastOrDefault(e => SchedulerKinds.Contains(e.Kind));
        var rule = blocks.Any(b => b.Pinned) ? "pinned"
            : item.NotBefore is { } nb && nb > now ? "notBefore"
            : item.TimeClass == TimeClass.DeadlineBound || commitment is not null ? "deadline"
            : "rank";
        var why = blocks.Count == 0 && last is null ? null : new WhyDto(rule, last?.Kind,
            last?.CauseWorkItemId is { } cause ? titles.GetValueOrDefault(cause) : null,
            [.. pushed.Where(p => titles.ContainsKey(p.WorkItemId!.Value)).GroupBy(p => p.WorkItemId!.Value).Select(g => g.First())
                .Select(p => new PushedDto(p.WorkItemId!.Value, titles[p.WorkItemId!.Value], p.Kind, MemberWork.ParseSpans(p.After)))]);

        var history = events.Select(e => new HistoryDto(e.Kind, e.At,
            e.ActorId is { } a ? actors.GetValueOrDefault(a) : null, e.ActorId == me.Id, e.Changed, e.ReasonCode,
            // Scheduler reasons are English text; the UI words them itself. Keep only what a person wrote.
            e.ActorId is null ? null : e.Reason,
            e.CauseWorkItemId is { } c ? titles.GetValueOrDefault(c) : null, MemberWork.ParseSpans(e.After))).ToList();

        // How it got here, for the card's first line. MCP work is known by its Created event.
        var origin = events.Any(e => e.Kind == PlanEventKind.Created && e.Reason == Mcp.AgentService.AddedThroughMcp) ? "mcp"
            : item.TriggerEventId is not null ? "trigger"
            : item.ExternalItemId is not null ? "connector"
            : item.RecurringWorkId is not null || item.RoutineId is not null ? "routine"
            : "app";

        var remaining = blocks.Sum(b => (int)((b.End - (b.Start > now ? b.Start : now)).TotalMinutes));
        return new TaskPanelDto(
            item.Id, item.Title, item.Notes, item.Status, item.TimeClass, item.Horizon, item.Rank, item.Tags,
            sources, MemberWork.Trigger(item, triggers), MemberWork.Policy(item, triggers, policies),
            item.TargetAt ?? commitment?.DueAt, item.DeadlineAt, MoveReasons.WindowEnd(item.DeadlineAt, commitment?.DueAt),
            commitment is null ? null : new CommitmentRefDto(commitment.Id, commitment.DueAt, commitment.EstimateSeconds, commitment.State),
            item.EffortSeconds, item.ManagerEffortSeconds, item.HintEffortSeconds, item.EffectiveEffortSeconds,
            remaining > 0 ? remaining : (int)Math.Ceiling(item.EffectiveEffortSeconds / 60.0),
            item.MinBlockMinutes, item.Splittable, context, [.. blocks.Select(b => new SpanDto(b.Start, b.End))], why, history,
            started, item.OwnerId == me.Id, me.CanEdit(item), recap,
            // Someone gave it to me and I haven't replied: the panel offers the reply, and its time is only held.
            Waiting: item.OwnerId == me.Id && await Attention.AttentionItems.ToAccept(db, me).AnyAsync(i => i.Id == id, ct),
            Origin: origin, CreatedAt: item.CreatedAt, CreatedBy: item.CreatedById == me.Id ? null : actors.GetValueOrDefault(item.CreatedById),
            Agents: [.. agents.Select(a => new AgentSessionDto(a.Id, a.Repo, a.Branch, a.Thread, a.Client, a.StateAt(now),
                a.StartedAt, a.LastSeenAt, a.FinishedAt, a.Summary, a.PullRequestUrl))]);
    }
}
