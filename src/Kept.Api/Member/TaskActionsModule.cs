using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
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
    IReadOnlyList<Kept.Api.Tasks.Details.TaskPersonDto>? People = null, bool DetailsAvailable = false);

public sealed record MoveRequest(DateTimeOffset Start, int? Minutes = null, string? ReasonCode = null, string? Note = null);

public sealed record MoveResultDto(bool PastWindow, DateTimeOffset? WindowEnd, SpanDto Placed);

public sealed record TagsRequest(string[] Tags);

/// <summary>
/// The task panel and its one-tap actions: GET /api/tasks/{id}/panel, POST .../start, .../done, .../not-done,
/// .../move, PUT .../tags. Moving inside the window needs no reason; past it a reason is required, the move is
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
            });
        });

        tasks.MapPost("/start", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            if (item.Status != WorkStatus.Open)
            {
                return Results.Conflict();
            }

            var now = clock.GetUtcNow();
            var open = await db.TimeEntries.Where(e => e.UserId == me.Id && e.End == null).ToListAsync(ct);
            if (open.FirstOrDefault(e => e.WorkItemId == id) is { } running)
            {
                return Results.Ok(new { startedAt = running.Start });
            }

            // One thing at a time: starting this stops whatever else was running.
            foreach (var entry in open)
            {
                entry.End = now;
            }

            db.TimeEntries.Add(new TimeEntry { OrgId = me.OrgId, UserId = me.Id, WorkItemId = id, Start = now, Source = TimeEntrySource.Prompt });
            db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Started, At = now });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { startedAt = now });
        });

        tasks.MapPost("/done", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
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

            var now = clock.GetUtcNow();
            if (item.Status != WorkStatus.Done)
            {
                item.Status = WorkStatus.Done;
                item.CompletedAt = now;
                item.UpdatedAt = now;
                foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == id && e.End == null).ToListAsync(ct))
                {
                    entry.End = now;
                }

                foreach (var commitment in await db.Commitments.Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).ToListAsync(ct))
                {
                    commitment.State = commitment.DueAt >= now ? CommitmentState.Kept : CommitmentState.Missed;
                    commitment.ClosedAt = now;
                }

                db.PlanEvents.Add(new PlanEvent { OrgId = me.OrgId, WorkItemId = id, UserId = item.OwnerId, ActorId = me.Id, Kind = PlanEventKind.Completed, At = now });
                await db.SaveChangesAsync(ct);
                if (item.OwnerId == me.Id)
                {
                    await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
                }
            }

            return Results.Ok(TaskDto.From(item));
        });

        // "Not done" at its slot: the time it had doesn't count as worked, and it goes back into the plan after that slot.
        tasks.MapPost("/not-done", async (Guid id, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            var now = clock.GetUtcNow();
            var current = await db.ScheduledBlocks
                .Where(b => b.UserId == me.Id && b.WorkItemId == id && b.Start <= now && b.End > now.AddHours(-12))
                .OrderByDescending(b => b.Start).FirstOrDefaultAsync(ct);
            var after = current is { } c && c.End > now ? c.End : now.AddMinutes(30);
            if (current is not null)
            {
                db.ScheduledBlocks.Remove(current);
            }

            foreach (var entry in await db.TimeEntries.Where(e => e.WorkItemId == id && e.End == null).ToListAsync(ct))
            {
                entry.End = now;
            }

            item.NotBefore = after;
            item.UpdatedAt = now;
            db.PlanEvents.Add(new PlanEvent
            {
                OrgId = me.OrgId, WorkItemId = id, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.NotDone, At = now,
                Before = current is null ? null : MemberWork.Spans([new SpanDto(current.Start, current.End)]),
            });
            await db.SaveChangesAsync(ct);
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
            return Results.Ok(TaskDto.From(item));
        });

        tasks.MapPost("/move", async (Guid id, MoveRequest request, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, PlanningService planning, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var item = await db.WorkItems.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id && i.Status == WorkStatus.Open, ct);
            if (item is null)
            {
                return Results.NotFound();
            }

            var now = clock.GetUtcNow();
            var start = request.Start.ToUniversalTime();
            if (start < now.AddMinutes(-1) || start > now.AddDays(60) || request.Minutes is < 1 or > 24 * 60)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["start"] = ["Pick a time from now up to 60 days ahead."] });
            }

            var blocks = await db.ScheduledBlocks.Where(b => b.UserId == me.Id && b.WorkItemId == id && b.End > now).OrderBy(b => b.Start).ToListAsync(ct);
            var planned = blocks.Sum(b => (int)((b.End - (b.Start > now ? b.Start : now)).TotalMinutes));
            var remaining = planned > 0 ? planned : (int)Math.Ceiling(item.EffectiveEffortSeconds / 60.0);
            var minutes = Math.Max(1, Math.Min(remaining, request.Minutes ?? remaining));
            var end = start.AddMinutes(minutes);

            var commitment = await db.Commitments.Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
            var windowEnd = MoveReasons.WindowEnd(item.DeadlineAt, commitment?.DueAt);
            var pastWindow = MoveReasons.IsPastWindow(end, windowEnd);
            var code = string.IsNullOrWhiteSpace(request.ReasonCode) ? null : request.ReasonCode;
            if (MoveReasons.Validate(pastWindow, code, request.Note) is { } problem)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["reasonCode"] = [problem] });
            }

            var before = blocks.Select(b => new SpanDto(b.Start, b.End)).ToList();
            foreach (var b in blocks)
            {
                if (b.Start < now)
                {
                    b.End = now; // the part already under way stays as it was
                }
                else
                {
                    db.ScheduledBlocks.Remove(b);
                }
            }

            // Placed by hand: the scheduler keeps it there, and plans anything left over after it.
            db.ScheduledBlocks.Add(new ScheduledBlock { OrgId = me.OrgId, UserId = me.Id, WorkItemId = id, Start = start, End = end, Pinned = true, PlannedAt = now });
            item.NotBefore = start;
            item.UpdatedAt = now;

            if (commitment is not null && end > commitment.DueAt)
            {
                commitment.State = CommitmentState.Renegotiated;
                commitment.ClosedAt = now;
                db.Commitments.Add(new Commitment { OrgId = me.OrgId, WorkItemId = id, CommittedById = me.Id, DueAt = end, EstimateSeconds = commitment.EstimateSeconds, State = CommitmentState.Open, CreatedAt = now });
            }

            db.PlanEvents.Add(new PlanEvent
            {
                OrgId = me.OrgId,
                WorkItemId = id,
                UserId = me.Id,
                ActorId = me.Id,
                Kind = pastWindow ? PlanEventKind.MovedPastWindow : PlanEventKind.Moved,
                ReasonCode = code,
                Reason = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                Before = MemberWork.Spans(before),
                After = MemberWork.Spans([new SpanDto(start, end)]),
                At = now,
            });
            await db.SaveChangesAsync(ct);
            await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock), MemberWork.LocalDate(start, me.TimeZone));
            return Results.Ok(new MoveResultDto(pastWindow, windowEnd, new SpanDto(start, end)));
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
    }

    private static readonly PlanEventKind[] SchedulerKinds = [PlanEventKind.Scheduled, PlanEventKind.Moved, PlanEventKind.Split, PlanEventKind.Shrunk, PlanEventKind.MovedPastWindow];

    internal static async Task<TaskPanelDto> PanelAsync(Actor me, WorkItem item, KeptDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var id = item.Id;
        var (triggers, policies) = await MemberWork.PoliciesAsync(db, [item], ct);
        var commitment = await db.Commitments.AsNoTracking().Where(c => c.WorkItemId == id && c.State == CommitmentState.Open).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        var context = item.ContextId is { } cid ? await db.Contexts.AsNoTracking().Where(c => c.Id == cid).Select(c => c.Name).SingleOrDefaultAsync(ct) : null;
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == id && b.End > now).OrderBy(b => b.Start).ToListAsync(ct);
        var started = await db.TimeEntries.AsNoTracking().Where(e => e.WorkItemId == id && e.UserId == me.Id && e.End == null).Select(e => (DateTimeOffset?)e.Start).FirstOrDefaultAsync(ct);
        var events = await db.PlanEvents.AsNoTracking().Where(e => e.WorkItemId == id).OrderBy(e => e.At).ThenBy(e => e.Id).Take(200).ToListAsync(ct);
        var pushed = await db.PlanEvents.AsNoTracking()
            .Where(e => e.CauseWorkItemId == id && e.UserId == me.Id && e.WorkItemId != null && e.At > now.AddDays(-7))
            .OrderByDescending(e => e.At).Take(20).ToListAsync(ct);

        var titleIds = pushed.Select(e => e.WorkItemId!.Value).Concat(events.Where(e => e.CauseWorkItemId != null).Select(e => e.CauseWorkItemId!.Value)).Distinct().ToList();
        // Only titles the caller may see: their own work and unassigned work, or anything for a manager.
        var titles = await db.WorkItems.AsNoTracking().Where(w => titleIds.Contains(w.Id) && (me.IsManager || w.OwnerId == me.Id || w.OwnerId == null))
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

        if (item.RecurringWorkId is not null)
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

        var remaining = blocks.Sum(b => (int)((b.End - (b.Start > now ? b.Start : now)).TotalMinutes));
        return new TaskPanelDto(
            item.Id, item.Title, item.Notes, item.Status, item.TimeClass, item.Horizon, item.Rank, item.Tags,
            sources, MemberWork.Trigger(item, triggers), MemberWork.Policy(item, triggers, policies),
            item.TargetAt ?? commitment?.DueAt, item.DeadlineAt, MoveReasons.WindowEnd(item.DeadlineAt, commitment?.DueAt),
            commitment is null ? null : new CommitmentRefDto(commitment.Id, commitment.DueAt, commitment.EstimateSeconds, commitment.State),
            item.EffortSeconds, item.ManagerEffortSeconds, item.HintEffortSeconds, item.EffectiveEffortSeconds,
            remaining > 0 ? remaining : (int)Math.Ceiling(item.EffectiveEffortSeconds / 60.0),
            item.MinBlockMinutes, item.Splittable, context, [.. blocks.Select(b => new SpanDto(b.Start, b.End))], why, history,
            started, item.OwnerId == me.Id, me.CanEdit(item), recap);
    }
}
