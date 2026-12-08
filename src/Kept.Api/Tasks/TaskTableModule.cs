using System.Security.Claims;
using Kept.Api.Attention;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Api.Teams;
using Kept.Core.Agents;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tasks;

/// <summary>The latest run of the person's coding agents on a task.</summary>
public sealed record TaskRowAgentDto(AgentSessionState State, string? Client, string Repo, DateTimeOffset LastSeenAt, DateTimeOffset? FinishedAt, string? PullRequestUrl);

/// <summary>
/// The last thing that happened to a task: a history kind (created, updated, completed, moved, missed, waiting…) or
/// "agent" for an agent's run. By is "you", "agent", "kept" (the planner) or "person" with their name.
/// </summary>
public sealed record TaskRowActivityDto(DateTimeOffset At, string Kind, string By, string? Name);

/// <summary>Whose task it is.</summary>
public sealed record TaskRowOwnerDto(Guid Id, string Name);

/// <summary>
/// One row of the tasks table: the task, whose it is, where it came from, when it is next on their plan (null when it
/// isn't), its latest agent run, and its last activity. AwaitingReply: someone gave it to the owner and they haven't
/// accepted it yet.
/// </summary>
public sealed record TaskRowDto(
    Guid Id, string Title, TaskRowOwnerDto Owner, WorkStatus Status, TimeClass TimeClass, Horizon Horizon, DateTimeOffset? DeadlineAt, DateTimeOffset? TargetAt,
    DateTimeOffset? WaitingUntil, bool AwaitingReply, IReadOnlyList<SourceDto> Sources, DateTimeOffset? PlannedAt,
    TaskRowAgentDto? Agent, TaskRowActivityDto Activity, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt);

/// <summary>
/// GET /api/tasks/table?who= (issues #145, #173): the tasks on All work. Open and waiting tasks all, done and dropped ones
/// from the last <see cref="ClosedDays"/> days. It reads the stored plan and never replans; filtering, search and sort
/// happen in the page. A window onto the work: changing a task stays in its card.
/// who: "me" (the default), or for a manager "all" (everyone they manage), a team id or a person id, by the Team page's
/// rule (<see cref="TeamAccess"/>). Someone else's private tasks never show.
/// </summary>
public sealed class TaskTableModule : IEndpointModule
{
    public const int ClosedDays = 30;
    public const int MaxRows = 1000;

    /// <summary>What the planner does on every replan (placing, moving, splitting) isn't activity on the task.</summary>
    private static readonly PlanEventKind[] PlannerNoise =
        [PlanEventKind.Scheduled, PlanEventKind.Moved, PlanEventKind.Split, PlanEventKind.Shrunk, PlanEventKind.Unscheduled];

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/tasks/table", async (string? who, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, TimeProvider clock,
            CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var (people, error) = await WhoseAsync(me, db, who, ct);
            if (error is not null)
            {
                return error;
            }

            var now = clock.GetUtcNow();
            var since = now.AddDays(-ClosedDays);

            var tasks = await db.WorkItems.AsNoTracking()
                .Where(w => w.OwnerId != null && people!.Contains(w.OwnerId.Value) && (w.OwnerId == me.Id || !w.Private)
                    && (w.Status == WorkStatus.Open || w.Status == WorkStatus.Waiting || (w.CompletedAt ?? w.UpdatedAt) >= since))
                .OrderBy(w => w.Status).ThenByDescending(w => w.UpdatedAt).Take(MaxRows)
                .ToListAsync(ct);
            var ids = tasks.Select(t => t.Id).ToList();

            var sources = await TaskSources.LoadAsync(db, tasks, null, me.OrgId, ct);
            var awaiting = (await ToAccept(db, ids).ToListAsync(ct)).ToHashSet();
            var planned = await db.ScheduledBlocks.AsNoTracking()
                .Where(b => people!.Contains(b.UserId) && b.End > now && b.WorkItemId != null && ids.Contains(b.WorkItemId.Value))
                .GroupBy(b => b.WorkItemId!.Value).Select(g => new { g.Key, Start = g.Min(b => b.Start) })
                .ToDictionaryAsync(x => x.Key, x => x.Start, ct);
            var agents = (await db.AgentSessions.AsNoTracking().Where(s => people!.Contains(s.UserId) && ids.Contains(s.WorkItemId)).ToListAsync(ct))
                .GroupBy(s => s.WorkItemId).ToDictionary(g => g.Key, g => g.MaxBy(s => s.LastSeenAt)!);
            var events = (await db.PlanEvents.AsNoTracking()
                    .Where(e => e.WorkItemId != null && ids.Contains(e.WorkItemId.Value) && !(e.ActorId == null && PlannerNoise.Contains(e.Kind)))
                    .GroupBy(e => e.WorkItemId!.Value).Select(g => g.OrderByDescending(e => e.At).First())
                    .ToListAsync(ct))
                .ToDictionary(e => e.WorkItemId!.Value);
            // Names of the people in the rows: whose it is, who gave it, and who last did something to it.
            var others = tasks.Select(t => t.OwnerId!.Value).Concat(tasks.Select(t => t.CreatedById))
                .Concat(events.Values.Where(e => e.ActorId is not null).Select(e => e.ActorId!.Value))
                .Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => others.Contains(u.Id) && u.OrgId == me.OrgId)
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

            TaskRowActivityDto Activity(WorkItem t)
            {
                var latest = new TaskRowActivityDto(t.CreatedAt, "created", t.CreatedById == me.Id ? "you" : "person", names.GetValueOrDefault(t.CreatedById));
                if (events.TryGetValue(t.Id, out var e) && e.At >= latest.At)
                {
                    var (by, name) = e.ActorId switch
                    {
                        null => ("kept", (string?)null),
                        { } a when a == me.Id => ("you", null),
                        { } a => ("person", names.GetValueOrDefault(a)),
                    };
                    latest = new TaskRowActivityDto(e.At, JsonName(e.Kind), by, name);
                }

                if (agents.TryGetValue(t.Id, out var s) && (s.FinishedAt ?? s.LastSeenAt) > latest.At)
                {
                    latest = new TaskRowActivityDto(s.FinishedAt ?? s.LastSeenAt, "agent", "agent", s.Client);
                }

                return latest;
            }

            return Results.Ok(tasks.Select(t => new TaskRowDto(
                t.Id, t.Title, new TaskRowOwnerDto(t.OwnerId!.Value, names.GetValueOrDefault(t.OwnerId!.Value) ?? ""), t.Status, t.TimeClass, t.Horizon, t.DeadlineAt, t.TargetAt, t.WaitingUntil, awaiting.Contains(t.Id),
                sources.For(t), planned.TryGetValue(t.Id, out var at) ? at : null,
                agents.TryGetValue(t.Id, out var s) ? new TaskRowAgentDto(s.StateAt(now), s.Client, s.Repo, s.LastSeenAt, s.FinishedAt, s.PullRequestUrl) : null,
                Activity(t), t.CreatedAt, t.CompletedAt)).ToList());
        }).RequireAuthorization();

    /// <summary>
    /// Whose tasks: just me; or for a manager everyone they manage ("all"), one of their teams, or one of their people.
    /// The Team page's rule, so a manager sees here exactly who they see there.
    /// </summary>
    private static async Task<(List<Guid>? People, IResult? Error)> WhoseAsync(Actor me, KeptDbContext db, string? who, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(who) || who == "me")
        {
            return ([me.Id], null);
        }

        if (who == "all" || (Guid.TryParse(who, out var teamId) && await db.Teams.AnyAsync(t => t.Id == teamId, ct)))
        {
            var (scope, error) = await me.TeamScopeAsync(db, who, ct);
            return (scope?.People, error);
        }

        if (!Guid.TryParse(who, out var personId))
        {
            return (null, Results.NotFound());
        }

        if (await me.CanSeePersonAsync(db, personId, ct))
        {
            return ([personId], null);
        }

        return (null, await db.Users.AnyAsync(u => u.Id == personId && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound());
    }

    /// <summary>Of <paramref name="ids"/>, the tasks their owner hasn't accepted yet: <see cref="AttentionItems.ToAccept"/> for each owner.</summary>
    private static IQueryable<Guid> ToAccept(KeptDbContext db, List<Guid> ids) => db.WorkItems
        .Where(i => ids.Contains(i.Id) && (i.CreatedById != i.OwnerId || i.AwaitsAccept) && i.Status == WorkStatus.Open
            && !db.Commitments.Any(c => c.WorkItemId == i.Id && c.CommittedById == i.OwnerId)
            && !db.PlanEvents.Any(e => e.WorkItemId == i.Id && e.Kind == PlanEventKind.Claimed && e.ActorId == i.OwnerId))
        .Select(i => i.Id);

    /// <summary>"movedPastWindow", as the API writes enums.</summary>
    private static string JsonName(PlanEventKind kind)
    {
        var name = kind.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}
