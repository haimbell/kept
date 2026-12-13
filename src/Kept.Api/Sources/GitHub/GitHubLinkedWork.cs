using Kept.Api.Agents;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.GitHub;

/// <summary>An open task tied to a GitHub issue or PR ("owner/repo#45"). HasSource: by a GitHub source, not only by a URL.</summary>
public sealed record LinkedWork(Guid WorkItemId, Guid OwnerId, string Title, string Thread, string? Url, bool HasSource);

/// <summary>
/// Open tasks tied to a GitHub issue or PR, by an exact link only, nothing guessed: a GitHub source on the task (from
/// intake, or "linked:" by agent_started or add_task), the task's own link (add_task's source_url, from before those
/// were saved as sources), or the pull request an agent reported when it finished. When the issue closes or the PR
/// merges, each such task the signals on the thread don't already speak for gets a "done in GitHub" signal of its own
/// (<see cref="DoneAsync"/>): merged or completed, Kept closes the task (#192); not planned, a duplicate or closed
/// unmerged, Kept suggests done and the person decides. Only GitHub's state decides; what an agent says never does.
/// </summary>
public sealed class GitHubLinkedWork(KeptDbContext db, TimeProvider clock)
{
    /// <summary>The ExternalId prefix of a GitHub link made in Kept (by an agent or add_task): "linked:owner/repo#45".</summary>
    public const string LinkedPrefix = "linked:";

    /// <summary>Tasks found by a link pattern at most; each is checked exactly afterwards.</summary>
    private const int MaxMatches = 50;

    public static string LinkedId(string thread) => LinkedPrefix + thread;

    /// <summary>Open tasks tied to the thread, everyone's, or only <paramref name="ownerId"/>'s.</summary>
    public async Task<List<LinkedWork>> ForThreadAsync(string thread, Guid? ownerId, CancellationToken ct)
    {
        var hash = thread.LastIndexOf('#');
        if (hash <= 0) return [];
        var open = Open(ownerId);
        var bySource = await open
            .Join(db.WorkItemSources.AsNoTracking().Where(s => s.Provider == SignalProviders.GitHub && s.ThreadId == thread), w => w.Id, s => s.WorkItemId,
                (w, s) => new Found(w.Id, w.OwnerId!.Value, w.Title, s.ThreadId!, s.Url))
            .Take(MaxMatches).ToListAsync(ct);
        // A LIKE narrows it down ("acme/api/issues/45" or ".../pull/45/files"); ThreadOf says exactly which are this thread.
        var pattern = $"%github.com/{Escape(thread[..hash])}/%/{thread[(hash + 1)..]}%";
        var byUrl = await open.Where(w => w.SourceUrl != null && EF.Functions.ILike(w.SourceUrl, pattern))
            .Select(w => new Found(w.Id, w.OwnerId!.Value, w.Title, "", w.SourceUrl)).Take(MaxMatches).ToListAsync(ct);
        var byPullRequest = await db.AgentSessions.AsNoTracking().Where(s => s.PullRequestUrl != null && EF.Functions.ILike(s.PullRequestUrl, pattern))
            .Join(open, s => s.WorkItemId, w => w.Id, (s, w) => new Found(w.Id, w.OwnerId!.Value, w.Title, "", s.PullRequestUrl))
            .Take(MaxMatches).ToListAsync(ct);
        return Merge(bySource, [.. byUrl, .. byPullRequest]).Where(w => w.Thread == thread).ToList();
    }

    /// <summary>Every open task of the person's tied to a GitHub issue or PR: what polling checks when no signal on it is open.</summary>
    public async Task<List<LinkedWork>> ForOwnerAsync(Guid ownerId, CancellationToken ct)
    {
        var open = Open(ownerId);
        var bySource = await open
            .Join(db.WorkItemSources.AsNoTracking().Where(s => s.Provider == SignalProviders.GitHub && s.ThreadId != null), w => w.Id, s => s.WorkItemId,
                (w, s) => new Found(w.Id, w.OwnerId!.Value, w.Title, s.ThreadId!, s.Url))
            .Take(500).ToListAsync(ct);
        var byUrl = await open.Where(w => w.SourceUrl != null && EF.Functions.ILike(w.SourceUrl, "%github.com/%"))
            .Select(w => new Found(w.Id, w.OwnerId!.Value, w.Title, "", w.SourceUrl)).Take(200).ToListAsync(ct);
        var byPullRequest = await db.AgentSessions.AsNoTracking().Where(s => s.UserId == ownerId && s.PullRequestUrl != null)
            .Join(open, s => s.WorkItemId, w => w.Id, (s, w) => new Found(w.Id, w.OwnerId!.Value, w.Title, "", s.PullRequestUrl))
            .Take(200).ToListAsync(ct);
        return Merge(bySource, [.. byUrl, .. byPullRequest]);
    }

    /// <summary>
    /// Leaves out the tasks a signal on the same thread already speaks for (the issue assigned to them, the review asked
    /// of them, an earlier "done in GitHub"): those are resolved, or were, the usual way. And, unless
    /// <paramref name="finished"/>, those Kept already suggests done for (the PR merged and closed its issue too): one
    /// suggestion is enough. Finished work closes the task even when another thread only suggested it (#192).
    /// </summary>
    public async Task<List<LinkedWork>> WithoutOwnSignalAsync(IReadOnlyList<LinkedWork> work, CancellationToken ct, bool finished = false)
    {
        if (work.Count == 0) return [];
        var ids = work.Select(w => w.WorkItemId).Distinct().ToList();
        var spoken = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.WorkItemId != null && ids.Contains(s.WorkItemId.Value) && (s.SuggestDone || (s.Provider == SignalProviders.GitHub && s.ThreadId != null)))
            .Select(s => new { WorkItemId = s.WorkItemId!.Value, s.UserId, s.ThreadId, s.SuggestDone })
            .ToListAsync(ct);
        return [.. work.Where(w => !spoken.Any(s => s.WorkItemId == w.WorkItemId && ((s.SuggestDone && !finished) || (s.UserId == w.OwnerId && s.ThreadId == w.Thread))))];
    }

    /// <summary>
    /// The issue closed or the PR merged: one "done in GitHub" signal per person whose task is tied to it, for the sink.
    /// A task tied only by a URL gets the GitHub link saved first, so intake finds it by the thread like any other.
    /// </summary>
    /// <param name="closedAs">How it left (<see cref="GitHubSignals.ClosedAs(GitHubIssue)"/>): whether the sink closes the task or suggests it.</param>
    public async Task<List<Signal>> DoneAsync(IReadOnlyList<LinkedWork> work, DateTimeOffset at, SignalActor? by, string closedAs, string? title, CancellationToken ct)
    {
        work = await WithoutOwnSignalAsync(work, ct, GitHubSignals.Finished(closedAs));
        if (work.Count == 0) return [];
        var now = clock.GetUtcNow();
        foreach (var w in work.Where(w => !w.HasSource).DistinctBy(w => (w.WorkItemId, w.Thread)))
        {
            db.WorkItemSources.Add(new WorkItemSource
            {
                WorkItemId = w.WorkItemId, Provider = SignalProviders.GitHub, ExternalId = LinkedId(w.Thread), ThreadId = w.Thread,
                Url = w.Url is { Length: <= 2000 } u ? u : null, AddedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
        return [.. work.GroupBy(w => (w.OwnerId, w.Thread)).Select(g => GitHubSignals.Done(g.Key.OwnerId, g.Key.Thread, g.First().Url, string.IsNullOrWhiteSpace(title) ? g.First().Title : title, at, by, closedAs))];
    }

    private sealed record Found(Guid Id, Guid OwnerId, string Title, string Thread, string? Url);

    private IQueryable<WorkItem> Open(Guid? ownerId) =>
        db.WorkItems.AsNoTracking().Where(w => w.Status == WorkStatus.Open && w.OwnerId != null && (ownerId == null || w.OwnerId == ownerId));

    /// <summary>Sources as they are; URLs only when they really are a GitHub issue or PR, and only where no source already says so.</summary>
    private static List<LinkedWork> Merge(List<Found> bySource, List<Found> byUrl)
    {
        var linked = bySource.Select(f => new LinkedWork(f.Id, f.OwnerId, f.Title, f.Thread, f.Url, true)).ToList();
        foreach (var f in byUrl)
        {
            if (AgentSessionService.ThreadOf(f.Url) is not { } thread || linked.Any(l => l.WorkItemId == f.Id && l.Thread == thread)) continue;
            linked.Add(new LinkedWork(f.Id, f.OwnerId, f.Title, thread, f.Url, false));
        }

        return [.. linked.DistinctBy(l => (l.WorkItemId, l.Thread))];
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
