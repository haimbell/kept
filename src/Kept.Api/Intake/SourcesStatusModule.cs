using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Intake;

/// <summary>Today's signals from one source for the person, by what intake did.</summary>
public sealed record SourceCountsDto(int Received, int Created, int Linked, int Ignored, int Calendar);

/// <summary>
/// One source for the signed-in person. <c>Connected</c>: their own connection (user sources) or the org's (org sources).
/// <c>Error</c> is shown for their own connections and to admins only. <c>OpenTasks</c>: their open work from it.
/// </summary>
public sealed record SourceStatusDto(
    string Provider,
    string Name,
    ConnectionScope Scope,
    bool NeedsConsent,
    bool Connected,
    Guid? ConnectionId,
    string? DisplayName,
    ConnectionStatus? Status,
    DateTimeOffset? LastSyncAt,
    string? Error,
    SourceCountsDto Today,
    int OpenTasks,
    bool Sample = false,
    Guid? SampleConnectionId = null);

/// <summary>What a manager may know of a person's sources: connected or not, per provider. Never what came in.</summary>
public sealed record PersonConnectedDto(Guid UserId, string Name, IReadOnlyDictionary<string, bool> Connected);

public sealed record SourcesStatusDto(IReadOnlyList<SourceStatusDto> Sources, IReadOnlyList<PersonConnectedDto> Team);

/// <summary><c>GET /api/sources/status</c>: the person's sources (connected, last sync, error, today's counts) and, for managers, their team's connected yes or no.</summary>
public sealed class SourcesStatusModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/sources/status", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, IEnumerable<SourceDescriptor> descriptors,
            TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var catalog = descriptors.GroupBy(d => d.Provider).Select(g => g.First()).ToList();
            var connections = await db.Connections.AsNoTracking().Where(c => c.Status != ConnectionStatus.Disconnected).ToListAsync(ct);
            foreach (var extra in connections.Select(c => c.Provider).Distinct().Where(x => catalog.All(d => d.Provider != x)).ToList())
            {
                var scope = connections.First(c => c.Provider == extra).Scope;
                catalog.Add(new SourceDescriptor(extra, IntakeRules.ProviderName(extra), scope));
            }

            var errors = await db.JobLeases.AsNoTracking().Where(j => j.ConnectionId != null).ToDictionaryAsync(j => j.ConnectionId!.Value, j => j.LastError, ct);
            var webhooksOn = await db.ResponsePolicies.AnyAsync(x => x.Source == TriggerSource.Webhook && x.Status == PolicyStatus.On, ct);

            var from = IncomingQueries.StartOfToday(me, clock);
            var counts = await db.IncomingSignals.AsNoTracking().Where(s => s.UserId == me.Id && s.ReceivedAt >= from)
                .GroupBy(s => new { s.Provider, s.Outcome }).Select(g => new { g.Key.Provider, g.Key.Outcome, Count = g.Count() }).ToListAsync(ct);
            var open = await db.WorkItemSources.AsNoTracking()
                .Where(s => db.WorkItems.Any(w => w.Id == s.WorkItemId && w.OwnerId == me.Id && w.Status == WorkStatus.Open))
                .GroupBy(s => s.Provider).Select(g => new { Provider = g.Key, Count = g.Select(x => x.WorkItemId).Distinct().Count() }).ToListAsync(ct);

            var sources = catalog.Select(d =>
            {
                // The real connection first; a sample one of the same provider is offered for removal beside it.
                var mine = (d.Scope == ConnectionScope.User
                    ? connections.Where(c => c.Provider == d.Provider && c.Scope == ConnectionScope.User && c.UserId == me.Id)
                    : connections.Where(c => c.Provider == d.Provider && c.Scope == ConnectionScope.Org)).OrderBy(c => c.IsSample).ThenBy(c => c.ConnectedAt).ToList();
                var connection = mine.FirstOrDefault();
                var sampleBeside = connection is { IsSample: false } ? mine.FirstOrDefault(c => c.IsSample) : null;
                var connected = connection is not null || (d.Provider == SignalProviders.Webhook && webhooksOn);
                var details = connection is not null && (connection.Scope == ConnectionScope.User || me.IsAdmin);
                int Count(IntakeOutcome o) => counts.Where(c => c.Provider == d.Provider && c.Outcome == o).Sum(c => c.Count);
                return new SourceStatusDto(
                    d.Provider, d.Name, d.Scope, d.NeedsConsent, connected, connection?.Id,
                    details ? connection!.DisplayName : null,
                    connection?.Status,
                    connection?.LastSyncedAt,
                    details ? errors.GetValueOrDefault(connection!.Id) : null,
                    new SourceCountsDto(counts.Where(c => c.Provider == d.Provider).Sum(c => c.Count), Count(IntakeOutcome.Created), Count(IntakeOutcome.Linked),
                        Count(IntakeOutcome.Ignored), Count(IntakeOutcome.Calendar)),
                    open.FirstOrDefault(o => o.Provider == d.Provider)?.Count ?? 0,
                    connection?.IsSample ?? false,
                    sampleBeside?.Id);
            }).ToList();

            var team = new List<PersonConnectedDto>();
            if (me.IsManager)
            {
                var people = me.IsAdmin
                    ? await db.Users.AsNoTracking().Where(u => u.OrgId == me.OrgId && u.Id != me.Id).Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct)
                    : await db.Users.AsNoTracking().Where(u => u.Id != me.Id && db.TeamMembers.Any(m => m.UserId == u.Id && db.Teams.Any(t => t.Id == m.TeamId && t.ManagerId == me.Id)))
                        .Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
                var personal = catalog.Where(d => d.Scope == ConnectionScope.User).Select(d => d.Provider).ToList();
                team = [.. people.OrderBy(u => u.DisplayName).Select(u => new PersonConnectedDto(u.Id, u.DisplayName,
                    personal.ToDictionary(x => x, x => connections.Any(c => c.Scope == ConnectionScope.User && c.UserId == u.Id && c.Provider == x && !c.IsSample))))];
            }

            return Results.Ok(new SourcesStatusDto(sources, team));
        }).RequireAuthorization();
}
