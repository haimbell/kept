using System.Security.Claims;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Core.Agents;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Agents;

/// <summary>
/// A task's latest agent run on a day, for My agents on Today (issue #150): the run, its task, and when it was first
/// and last heard from on that day (null when it was quiet all day). Runs never take room in the plan.
/// </summary>
/// <param name="TaskOpen">The task still waits on the person; once they mark it done it doesn't.</param>
/// <param name="DoneInSource">"merged" or "closed": the issue or PR looks done in GitHub and Kept suggests done (issue #183).</param>
/// <param name="DoneSignalId">The Incoming signal that suggests it: Mark done confirms it there (POST /api/incoming/{id}/done).</param>
public sealed record AgentDayRunDto(
    Guid Id, string Repo, string Branch, string? Thread, string? Client, AgentSessionState State,
    DateTimeOffset StartedAt, DateTimeOffset LastSeenAt, DateTimeOffset? FinishedAt, string? Summary, string? PullRequestUrl,
    Guid TaskId, string TaskTitle, bool TaskPlanned, DateTimeOffset? DayFrom, DateTimeOffset? DayTo,
    bool TaskOpen = true, string? DoneInSource = null, Guid? DoneSignalId = null);

public sealed record AgentDayDto(IReadOnlyList<AgentDayRunDto> Runs);

/// <summary>
/// GET /api/agent-runs?date=yyyy-MM-dd: the signed-in person's own agents' runs on that day (theirs only, never a
/// teammate's), one per task: its latest run, preferring one heard from that day. A run heard from that day shows its part of the day. A run quiet all day shows only while its task is open
/// and it waits on the person (heard from in the last 30 days): idle since an earlier day, or finished earlier and not yet
/// reviewed. Once the person marks the task done, later days leave it out.
/// </summary>
public sealed class AgentDayModule : IEndpointModule
{
    /// <summary>Quiet runs listed at most, most recently heard from first.</summary>
    public const int MaxQuiet = 20;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/agent-runs", async (DateOnly? date, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            var day = date ?? me.Today(clock);
            var start = Midnight(day, me.TimeZone);
            var end = Midnight(day.AddDays(1), me.TimeZone);
            var now = clock.GetUtcNow();

            var rows = await (
                from s in db.AgentSessions.AsNoTracking()
                join w in db.WorkItems.AsNoTracking() on s.WorkItemId equals w.Id
                where s.UserId == me.Id && s.StartedAt < end && s.LastSeenAt >= start.AddDays(-30)
                select new { Session = s, w.Title, w.Status, w.CompletedAt })
                .ToListAsync(ct);
            // One per task (#183): its latest run, one heard from this day first. Quiet all day, the task long done or
            // dropped, or done before this day: nothing to show.
            var heard = rows.Select(r => (r.Session, r.Title, r.Status, r.CompletedAt, Part: r.Session.HeardBetween(start, end)))
                .GroupBy(r => r.Session.WorkItemId)
                .Select(g => g.OrderByDescending(r => r.Part is not null).ThenByDescending(r => r.Session.LastSeenAt).First())
                .ToList();
            var shown = heard.Where(r => r.Part is not null).ToList();
            shown.AddRange(heard
                .Where(r => r.Part is null && r.Session.LastSeenAt < start && (r.Status == WorkStatus.Open || r.CompletedAt >= start))
                .OrderByDescending(r => r.Session.LastSeenAt).Take(MaxQuiet));

            var ids = shown.Select(r => r.Session.WorkItemId).Distinct().ToList();
            var planned = await db.ScheduledBlocks.AsNoTracking().Where(b => ids.Contains(b.WorkItemId!.Value) && b.End > now)
                .Select(b => b.WorkItemId!.Value).Distinct().ToListAsync(ct);
            // Merged or closed in GitHub: the person's "looks done", theirs to confirm (an agent never marks it done).
            var looksDone = (await db.IncomingSignals.AsNoTracking()
                    .Where(s => s.UserId == me.Id && s.SuggestDone && s.WorkItemId != null && ids.Contains(s.WorkItemId.Value))
                    .OrderByDescending(s => s.ResolvedAt).Select(s => new { s.Id, WorkItemId = s.WorkItemId!.Value, s.HintsJson }).ToListAsync(ct))
                .DistinctBy(s => s.WorkItemId).ToDictionary(s => s.WorkItemId, s => (s.Id, As: ClosedAs(s.HintsJson)));

            return Results.Ok(new AgentDayDto([.. shown.OrderBy(r => r.Session.StartedAt).Select(r =>
            {
                var open = r.Status == WorkStatus.Open;
                var done = open && looksDone.TryGetValue(r.Session.WorkItemId, out var d) ? d : ((Guid Id, string As)?)null;
                return new AgentDayRunDto(
                    r.Session.Id, r.Session.Repo, r.Session.Branch, r.Session.Thread, r.Session.Client, r.Session.StateAt(now),
                    r.Session.StartedAt, r.Session.LastSeenAt, r.Session.FinishedAt, r.Session.Summary, r.Session.PullRequestUrl,
                    r.Session.WorkItemId, r.Title, planned.Contains(r.Session.WorkItemId), r.Part?.From, r.Part?.To,
                    open, done?.As, done?.Id);
            })]));
        }).RequireAuthorization();

    /// <summary>"merged" when GitHub said so (<see cref="SignalHints.ClosedAs"/>), else "closed".</summary>
    private static string ClosedAs(string? hintsJson)
    {
        try
        {
            return hintsJson is not null && JsonSerializer.Deserialize<Dictionary<string, string>>(hintsJson) is { } hints
                && hints.TryGetValue(SignalHints.ClosedAs, out var how) && how == "merged" ? "merged" : "closed";
        }
        catch (JsonException)
        {
            return "closed";
        }
    }

    private static DateTimeOffset Midnight(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}
