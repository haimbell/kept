using System.Security.Claims;
using Kept.Api.Planning;
using Kept.Api.Platform;
using Kept.Core.Load;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Teams;

public sealed record WeekPointDto(DateOnly WeekStart, int? Percent, int? MinPercent, int? MaxPercent, LoadStatus Status);

/// <summary>state: open, kept, missed or renegotiated, with a done-on-time task counting as kept and a passed one as missed.</summary>
public sealed record CommitmentDto(Guid TaskId, string Title, DateTimeOffset DueAt, CommitmentState State, DateTimeOffset? ClosedAt);

public sealed record CommitmentsDto(int Kept, int Missed, int Renegotiated, int Open, IReadOnlyList<CommitmentDto> Recent);

/// <summary>estimateRatio: actual time ÷ estimate over tasks done in the period (1.3 = work takes 30% longer). Totals only, never timestamps.</summary>
public sealed record PersonHistoryDto(IReadOnlyList<WeekPointDto> Weeks, CommitmentsDto Commitments, IReadOnlyList<MovedDto> Moved, double? EstimateRatio, ClientEmailsDto? ClientEmails);

/// <summary>GET /api/people/{id}/history?weeks=8: load history, commitments kept or missed, moves past the window, estimate accuracy.</summary>
public sealed class PersonHistoryModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/people/{id:guid}/history", async (Guid id, int? weeks, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db,
            TeamLoadService loads, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            if (!await me.CanSeePersonAsync(db, id, ct))
            {
                return await db.Users.AnyAsync(u => u.Id == id && u.OrgId == me.OrgId, ct) ? Results.Forbid() : Results.NotFound();
            }

            var count = Math.Clamp(weeks ?? 8, 1, 26);
            var now = clock.GetUtcNow();
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, ct);
            var zone = TeamLoadService.Zone(user.TimeZone);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            var load = (await loads.LoadAsync([id], today, await db.FirstDayAsync(id, ct), count, ct)).Single();
            var targets = await db.LoadTargets.AsNoTracking().ToListAsync(ct);
            var teamIds = await db.TeamMembers.Where(m => m.UserId == id).Select(m => m.TeamId).ToListAsync(ct);
            var points = load.Weeks.Select(w =>
            {
                var range = LoadTargets.Resolve(targets, id, user.JobRole, teamIds, TeamLoadService.Holds(w.WeekStart, today) ? today : w.WeekStart);
                return new WeekPointDto(w.WeekStart, w.Percent, range?.MinPercent, range?.MaxPercent, LoadCalculator.Classify(w, range));
            }).ToList();

            var from = PlanningCalendar.At(load.Weeks[0].WeekStart, TimeOnly.MinValue, zone);
            var to = PlanningCalendar.At(load.Current.WeekStart.AddDays(7), TimeOnly.MinValue, zone);

            var commitments = await db.Commitments.AsNoTracking()
                .Where(c => c.CommittedById == id && c.DueAt >= from && c.DueAt < to)
                .Join(db.WorkItems, c => c.WorkItemId, i => i.Id, (c, i) => new { c, Title = i.Private && i.OwnerId != me.Id ? WorkItem.PrivateTitle : i.Title, i.Status, i.CompletedAt })
                .OrderByDescending(x => x.c.DueAt)
                .ToListAsync(ct);
            var effective = commitments.Select(x =>
            {
                var doneInTime = x.Status == WorkStatus.Done && x.CompletedAt <= x.c.DueAt;
                var state = x.c.State switch
                {
                    CommitmentState.Open when doneInTime => CommitmentState.Kept,
                    CommitmentState.Open when x.c.DueAt < now => CommitmentState.Missed,
                    var s => s,
                };
                return new CommitmentDto(x.c.WorkItemId, x.Title, x.c.DueAt, state, x.c.ClosedAt ?? (doneInTime ? x.CompletedAt : null));
            }).ToList();

            // Estimate accuracy over done tasks with recorded time: totals per task only.
            var done = await db.WorkItems.AsNoTracking()
                .Where(i => i.OwnerId == id && i.Status == WorkStatus.Done && i.CompletedAt >= from && i.CompletedAt < to)
                .Select(i => new { i.Id, Estimate = i.EffortSeconds ?? i.ManagerEffortSeconds ?? i.HintEffortSeconds })
                .ToListAsync(ct);
            var doneIds = done.Where(d => d.Estimate > 0).Select(d => d.Id).ToList();
            var spent = (await db.TimeEntries.AsNoTracking()
                    .Where(e => e.UserId == id && e.WorkItemId != null && doneIds.Contains(e.WorkItemId.Value) && e.End != null)
                    .Select(e => new { WorkItemId = e.WorkItemId!.Value, e.Start, End = e.End!.Value })
                    .ToListAsync(ct))
                .GroupBy(e => e.WorkItemId)
                .ToDictionary(g => g.Key, g => g.Sum(e => (e.End - e.Start).TotalSeconds));
            var measured = done.Where(d => spent.ContainsKey(d.Id) && d.Estimate > 0).ToList();
            double? ratio = measured.Count == 0 ? null : Math.Round(measured.Sum(d => spent[d.Id]) / measured.Sum(d => (double)d.Estimate!.Value), 2);

            return Results.Ok(new PersonHistoryDto(
                points,
                new CommitmentsDto(
                    effective.Count(c => c.State == CommitmentState.Kept),
                    effective.Count(c => c.State == CommitmentState.Missed),
                    effective.Count(c => c.State == CommitmentState.Renegotiated),
                    effective.Count(c => c.State == CommitmentState.Open),
                    [.. effective.Take(20)]),
                await ManagerReports.MovedPastWindowAsync(db, [id], from, to, ct),
                ratio,
                await ManagerReports.ClientEmailsAsync(db, [id], from, to, now, ct)));
        }).RequireAuthorization();
}
