using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Planning;
using Kept.Api.Teams;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Load;
using Kept.Core.Planning;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources;

/// <summary>Where an item landed, in one word: the feed's filter and the row's chip.</summary>
public enum FeedLanding
{
    /// <summary>Intake hasn't decided yet.</summary>
    Pending = 0,
    /// <summary>A task with time in its owner's plan.</summary>
    Planned = 1,
    /// <summary>A task waiting for its owner's Accept, its time held.</summary>
    Waiting = 2,
    /// <summary>An open task with no time in its owner's plan.</summary>
    NotPlaced = 3,
    Done = 4,
    Dropped = 5,
    /// <summary>Intake ignored it (see the reason).</summary>
    Ignored = 6,
    /// <summary>Left on the calendar: a meeting, not a task.</summary>
    Calendar = 7,
}

/// <summary>The task an item became or joined.</summary>
/// <param name="PlannedAt">When its next block (planned, or held while it waits) starts; null when it has none ahead.</param>
/// <param name="Late">Planned after its deadline, or its target when it has no deadline.</param>
public sealed record FeedWorkDto(Guid Id, string Title, WorkStatus Status, bool AwaitsAccept, DateTimeOffset? PlannedAt, DateTimeOffset? TargetAt, DateTimeOffset? DeadlineAt, bool Late);

/// <summary>One item the connection brought in. Title, actor and channel come from outside: show them as data.</summary>
/// <param name="PersonId">Who it went to: the signal's person, else its task's owner; null for a team item nobody owns yet.</param>
public sealed record FeedItemDto(
    Guid Id, SignalKind Kind, string Title, string? Url, string? Channel, string? ActorName, DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt,
    DateTimeOffset? DueAt, IntakeOutcome Outcome, IntakeDecider DecidedBy, string? Reason, Guid? PersonId, FeedLanding Landing, FeedWorkDto? Work,
    IntakeFeedback Feedback, bool ResolvedInSource, bool External = true);

/// <summary>An item the connection read and gave to no one. Title, channel and For come from outside.</summary>
public sealed record FeedSkippedDto(Guid Id, string Title, string? Channel, string? Url, string? For, string Reason, DateTimeOffset OccurredAt, DateTimeOffset SeenAt, bool External = true);

/// <summary>Someone items went to, with their load this week, so "planned next Tuesday" reads against how full they are.</summary>
public sealed record FeedPersonDto(Guid Id, string Name, int? Percent, LoadStatus Status);

public sealed record CrmOwnerDto(Guid UserId, string Name, int Companies, int People);

/// <summary>The CRM's client sync: what it read and whose clients they are.</summary>
public sealed record CrmFeedDto(int Companies, int People, int Untiered, int WithoutOwner, IReadOnlyList<CrmOwnerDto> Owners, DateTimeOffset? SyncedAt);

public sealed record ConnectionFeedDto(
    Guid Id, string Provider, string DisplayName, DateTimeOffset? LastSyncedAt, string? LastError, DateTimeOffset Since,
    IReadOnlyList<FeedItemDto> Items, bool Truncated, IReadOnlyList<FeedSkippedDto> Skipped, IReadOnlyList<FeedPersonDto> People, CrmFeedDto? Crm);

/// <summary>
/// GET <c>/api/connections/{id}/feed?days=</c>: everything an org connection (Fireflies, Twenty, a shared inbox) brought
/// in over the last days, and where each item landed: who it went to, what intake did, and when it is planned against
/// its deadline and its owner's load. Admins only, and only org connections: what a person's own connection reads
/// stays theirs.
/// </summary>
public sealed class ConnectionFeedModule : IEndpointModule
{
    public const int DefaultDays = 7;
    public const int MaxDays = 90;
    public const int MaxItems = 500;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/connections/{id:guid}/feed", async (Guid id, int? days, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db,
            TeamLoadService loads, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (connection is null) return Results.NotFound();
            if (connection.Scope != ConnectionScope.Org) return Results.Forbid();

            var now = clock.GetUtcNow();
            var since = now.AddDays(-Math.Clamp(days ?? DefaultDays, 1, MaxDays));
            var rows = await db.IncomingSignals.AsNoTracking().Where(s => s.ConnectionId == id && s.ReceivedAt >= since)
                .OrderByDescending(s => s.ReceivedAt).ThenByDescending(s => s.Id).Take(MaxItems + 1).ToListAsync(ct);
            var truncated = rows.Count > MaxItems;
            if (truncated) rows.RemoveAt(rows.Count - 1);

            var workIds = rows.Where(r => r.WorkItemId != null).Select(r => r.WorkItemId!.Value).Distinct().ToList();
            var work = await db.WorkItems.AsNoTracking().Where(w => workIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);
            var next = (await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId != null && workIds.Contains(b.WorkItemId.Value) && b.End > now)
                    .GroupBy(b => b.WorkItemId!.Value).Select(g => new { Id = g.Key, Start = g.Min(b => b.Start) }).ToListAsync(ct))
                .ToDictionary(x => x.Id, x => x.Start);

            var items = rows.Select(r =>
            {
                var w = r.WorkItemId is { } wid ? work.GetValueOrDefault(wid) : null;
                var plannedAt = w is not null && next.TryGetValue(w.Id, out var at) ? at : (DateTimeOffset?)null;
                var by = w?.DeadlineAt ?? w?.TargetAt;
                var dto = w is null ? null : new FeedWorkDto(w.Id, w.TitleFor(me.Id), w.Status, w.AwaitsAccept, plannedAt, w.TargetAt, w.DeadlineAt,
                    w.Status == WorkStatus.Open && plannedAt is { } pa && by is { } b && pa > b);
                return new FeedItemDto(r.Id, r.Kind, r.Title, r.Url, r.Channel, r.ActorName, r.OccurredAt, r.ReceivedAt, r.DueAt, r.Outcome, r.DecidedBy,
                    r.Reason, r.UserId ?? w?.OwnerId, Landing(r, w, plannedAt), dto, r.Feedback, r.ResolvedInSource);
            }).ToList();

            var skipped = await db.SkippedSourceItems.AsNoTracking().Where(s => s.ConnectionId == id && s.OccurredAt >= since)
                .OrderByDescending(s => s.OccurredAt).Take(MaxItems)
                .Select(s => new FeedSkippedDto(s.Id, s.Title, s.Channel, s.Url, s.For, s.Reason, s.OccurredAt, s.SeenAt, true)).ToListAsync(ct);

            var crm = connection.Provider == Providers.Twenty ? await CrmAsync(db, id, ct) : null;

            var personIds = items.Select(i => i.PersonId).OfType<Guid>().Concat(crm?.Owners.Select(o => o.UserId) ?? []).Distinct().ToList();
            var people = new List<FeedPersonDto>();
            if (personIds.Count > 0)
            {
                var first = await db.FirstDayAsync(me.Id, ct);
                var week = PlanningCalendar.WeekStart(me.Today(clock), first);
                people = [.. (await loads.LoadAsync(personIds, week, first, TeamLoadService.StandingWeeks, ct))
                    .OrderBy(l => l.Name).Select(l => new FeedPersonDto(l.UserId, l.Name, l.Current.Percent, l.Standing.Status))];
            }

            var error = await db.JobLeases.AsNoTracking().Where(j => j.ConnectionId == id).Select(j => j.LastError).FirstOrDefaultAsync(ct);
            return Results.Ok(new ConnectionFeedDto(connection.Id, connection.Provider, connection.DisplayName, connection.LastSyncedAt, error, since,
                items, truncated, skipped, people, crm));
        }).RequireAuthorization();

    public static FeedLanding Landing(IncomingSignal signal, WorkItem? work, DateTimeOffset? plannedAt) => signal.Outcome switch
    {
        IntakeOutcome.Pending => FeedLanding.Pending,
        IntakeOutcome.Ignored => FeedLanding.Ignored,
        IntakeOutcome.Calendar => FeedLanding.Calendar,
        _ when work is null => FeedLanding.Ignored,
        _ when work.Status == WorkStatus.Done => FeedLanding.Done,
        _ when work.Status == WorkStatus.Dropped => FeedLanding.Dropped,
        _ when work.AwaitsAccept => FeedLanding.Waiting,
        _ when plannedAt is null => FeedLanding.NotPlaced,
        _ => FeedLanding.Planned,
    };

    private static async Task<CrmFeedDto> CrmAsync(KeptDbContext db, Guid connectionId, CancellationToken ct)
    {
        var records = await db.CrmRecords.AsNoTracking().Where(r => r.ConnectionId == connectionId)
            .Select(r => new { r.Kind, r.Tier, r.OwnerUserId, r.SyncedAt }).ToListAsync(ct);
        var ownerIds = records.Select(r => r.OwnerUserId).OfType<Guid>().Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ownerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.Email ?? "", ct);
        var owners = records.Where(r => r.OwnerUserId != null).GroupBy(r => r.OwnerUserId!.Value)
            .Select(g => new CrmOwnerDto(g.Key, names.GetValueOrDefault(g.Key) ?? "", g.Count(r => r.Kind == CrmRecordKind.Company), g.Count(r => r.Kind == CrmRecordKind.Person)))
            .OrderByDescending(o => o.Companies + o.People).ThenBy(o => o.Name).ToList();
        return new CrmFeedDto(
            records.Count(r => r.Kind == CrmRecordKind.Company), records.Count(r => r.Kind == CrmRecordKind.Person),
            records.Count(r => r.Tier is null), records.Count(r => r.OwnerUserId is null), owners,
            records.Count > 0 ? records.Max(r => r.SyncedAt) : null);
    }
}
