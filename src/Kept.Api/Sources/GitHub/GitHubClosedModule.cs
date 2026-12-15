using System.Security.Claims;
using System.Text.Json;
using Kept.Api.Intake;
using Kept.Api.Member;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.GitHub;

/// <summary>How a task was before Kept closed it for its source, kept on that Completed event so Undo can put it back.</summary>
public sealed record SettledFrom(WorkStatus Status, DateTimeOffset? WaitingUntil);

/// <summary>A task Kept closed in the last day because its GitHub issue or PR is finished work. ClosedAs: "merged" or "completed".</summary>
public sealed record GitHubClosedDto(Guid Id, string Title, string? Url, string? ClosedAs, DateTimeOffset ClosedAt);

public sealed record GitHubClosedListDto(IReadOnlyList<GitHubClosedDto> Items);

/// <summary>
/// Today's "Closed for you" (#192): the person's tasks Kept closed in the last 24 hours (so a merge overnight still shows in the morning) because GitHub reported
/// the work finished (a PR merged, an issue closed as completed), and Undo for each. Undo opens the task again as it
/// was (open, or waiting until the same day) with its commitments, and Kept doesn't suggest it done again.
/// </summary>
public sealed class GitHubClosedWork(KeptDbContext db, PlanningService planning, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>How far back "Closed for you" looks: a day, not the calendar day, so overnight closures aren't missed.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public async Task<GitHubClosedListDto> TodayAsync(Actor me, CancellationToken ct)
    {
        var start = clock.GetUtcNow() - Window;
        var closed = await Settled(me.Id).Where(e => e.At >= start)
            .Join(db.WorkItems.AsNoTracking().Where(w => w.OwnerId == me.Id && w.Status == WorkStatus.Done), e => e.WorkItemId, w => (Guid?)w.Id,
                (e, w) => new { w.Id, w.Title, e.At })
            .OrderByDescending(x => x.At).Take(100).ToListAsync(ct);
        var ids = closed.Select(c => c.Id).ToList();
        var signals = (await db.IncomingSignals.AsNoTracking()
                .Where(s => s.Provider == SignalProviders.GitHub && s.UserId == me.Id && s.ResolvedInSource && s.WorkItemId != null && ids.Contains(s.WorkItemId.Value))
                .OrderByDescending(s => s.ResolvedAt).Select(s => new { WorkItemId = s.WorkItemId!.Value, s.Url, s.HintsJson }).ToListAsync(ct))
            .Select(s => (s.WorkItemId, s.Url, As: GitHubConnector.ClosedAsOf(s.HintsJson)))
            .Where(s => GitHubSignals.Finished(s.As))
            .DistinctBy(s => s.WorkItemId).ToDictionary(s => s.WorkItemId);
        // Only GitHub's (Twenty's are the morning cleanup's), and one line per task.
        return new([.. closed.Where(c => signals.ContainsKey(c.Id)).DistinctBy(c => c.Id)
            .Select(c => new GitHubClosedDto(c.Id, c.Title, signals[c.Id].Url, signals[c.Id].As, c.At))]);
    }

    /// <summary>Opens the task again as it was before Kept closed it. NotFound: not the person's, or not closed by Kept (or changed since).</summary>
    public async Task<TaskActionStatus> UndoAsync(Actor me, Guid taskId, CancellationToken ct)
    {
        var item = await db.WorkItems.SingleOrDefaultAsync(w => w.Id == taskId && w.OwnerId == me.Id && w.Status == WorkStatus.Done, ct);
        var settled = item is null ? null : await Settled(me.Id).Where(e => e.WorkItemId == taskId).OrderByDescending(e => e.At).FirstOrDefaultAsync(ct);
        if (item is null || settled is null)
        {
            return TaskActionStatus.NotFound;
        }

        var from = Parse(settled.Before);
        var now = clock.GetUtcNow();
        foreach (var commitment in await db.Commitments.Where(c => c.WorkItemId == taskId && (c.State == CommitmentState.Kept || c.State == CommitmentState.Missed) && c.ClosedAt == item.CompletedAt).ToListAsync(ct))
        {
            commitment.State = CommitmentState.Open;
            commitment.ClosedAt = null;
        }

        item.Status = from.Status == WorkStatus.Waiting ? WorkStatus.Waiting : WorkStatus.Open;
        item.WaitingUntil = item.Status == WorkStatus.Waiting ? from.WaitingUntil : null;
        item.CompletedAt = null;
        item.UpdatedAt = now;
        db.PlanEvents.Add(new PlanEvent
        {
            OrgId = me.OrgId, WorkItemId = taskId, UserId = me.Id, ActorId = me.Id, Kind = PlanEventKind.Reopened, Reason = "Not done after all: Kept had closed it for GitHub", At = now,
        });
        await db.SaveChangesAsync(ct);
        await MemberWork.ReplanAsync(planning, me.Id, ct, me.Today(clock));
        return TaskActionStatus.Ok;
    }

    /// <summary>Kept's "done in the source" events in the person's plan that nothing has come after (reopened, or done by hand since).</summary>
    private IQueryable<PlanEvent> Settled(Guid userId) =>
        db.PlanEvents.AsNoTracking().Where(e => e.UserId == userId && e.Kind == PlanEventKind.Completed && e.ReasonCode == IntakeService.DoneInSourceReason && e.WorkItemId != null
            && !db.PlanEvents.Any(x => x.WorkItemId == e.WorkItemId && x.At > e.At && (x.Kind == PlanEventKind.Reopened || x.Kind == PlanEventKind.Completed)));

    private static SettledFrom Parse(string? before)
    {
        try
        {
            return before is null ? new(WorkStatus.Open, null) : JsonSerializer.Deserialize<SettledFrom>(before, Json) ?? new(WorkStatus.Open, null);
        }
        catch (JsonException)
        {
            return new(WorkStatus.Open, null);
        }
    }
}

/// <summary>GET /api/github/closed: "Closed for you", the last 24 hours. POST /api/github/closed/{taskId}/undo: opens it again as it was.</summary>
public sealed class GitHubClosedModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/github/closed", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, GitHubClosedWork closed, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return Results.Ok(await closed.TodayAsync(me, ct));
        }).RequireAuthorization();

        app.MapPost("/api/github/closed/{id:guid}/undo", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, GitHubClosedWork closed, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return await closed.UndoAsync(me, id, ct) == TaskActionStatus.Ok ? Results.NoContent() : Results.NotFound();
        }).RequireAuthorization();
    }
}
