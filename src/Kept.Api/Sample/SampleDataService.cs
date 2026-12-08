using Kept.Api.Live;
using Kept.Api.Sources;
using Kept.Api.Sources.Sync;
using Kept.Api.Sources.Twenty;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Search;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sample;

/// <summary>What removing sample data deletes (or deleted), for the confirmation and the reply.</summary>
public sealed record SampleCounts(int Connections, int Signals, int Tasks, int Meetings, int Clients, int Alerts, int Notifications);

/// <param name="On">The person has at least one sample source.</param>
/// <param name="Providers">The person's sample sources, plus the sample CRM while it exists.</param>
/// <param name="Replaced">Providers where the person (or the org, for the CRM) also has the real one: offer to remove the sample.</param>
public sealed record SampleStatusDto(bool On, IReadOnlyList<string> Providers, IReadOnlyList<string> Replaced, SampleCounts Counts);

/// <summary>
/// "Try with sample data": connects sample Calendar, Gmail, Slack and GitHub for one person (and a sample Twenty CRM
/// for the org, shared by everyone trying it), runs their first sync, and removes all of it again. Everything a sample
/// source made is found through its connection (signals, the tasks and response-policy triggers they made, calendar
/// events, CRM records, alerts, notifications), so removing touches nothing the person made themselves.
/// </summary>
public sealed class SampleDataService(KeptDbContext db, ISecretProtector protector, SyncService sync, TimeProvider clock, ILiveNotifier live)
{
    /// <summary>The personal sample sources, in the order they first sync (calendar first, so meetings are known).</summary>
    public static readonly string[] PersonalProviders = [Providers.GoogleCalendar, Providers.Gmail, SignalProviders.Slack, SignalProviders.GitHub];

    private static readonly Dictionary<string, string> Names = new()
    {
        [Providers.GoogleCalendar] = "Sample calendar",
        [Providers.Gmail] = "Sample mailbox",
        [SignalProviders.Slack] = "Sample Slack",
        [SignalProviders.GitHub] = "Sample GitHub",
        [Providers.Twenty] = "Sample CRM",
    };

    public async Task<SampleStatusDto> StatusAsync(Guid userId, CancellationToken ct)
    {
        var all = await db.Connections.AsNoTracking().Where(c => c.Status != ConnectionStatus.Disconnected).ToListAsync(ct);
        var mine = all.Where(c => c.IsSample && c.UserId == userId).ToList();
        var crm = all.FirstOrDefault(c => c.IsSample && c.Provider == Providers.Twenty);
        var providers = mine.Select(c => c.Provider).Concat(crm is null ? [] : [crm.Provider]).Distinct().ToList();
        var replaced = providers.Where(p => all.Any(c => !c.IsSample && c.Provider == p && (c.UserId == userId || c.Scope == ConnectionScope.Org))).ToList();
        var counts = await CountAsync(await PlanAsync(userId, null, admin: false, ct), ct);
        return new SampleStatusDto(mine.Count > 0, providers, replaced, counts);
    }

    /// <summary>Connects every sample source the person doesn't have yet (skipping any they connected for real) and syncs them now.</summary>
    public async Task<IReadOnlyList<Guid>> StartAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var existing = await db.Connections.Where(c => c.Status != ConnectionStatus.Disconnected).ToListAsync(ct);
        var created = new List<Connection>();
        var crm = existing.FirstOrDefault(c => c.IsSample && c.Provider == Providers.Twenty);
        if (crm is null)
        {
            // The sample clients: without them no sample email is from a client. Shared by the org; kept apart from a real CRM.
            crm = New(Providers.Twenty, ConnectionScope.Org, null, userId, now,
                new TwentySettings(SampleCast.Link("twenty"), "sample", "tier", null, TasksEnabled: false).ToJson());
            created.Add(crm);
        }

        foreach (var provider in PersonalProviders)
        {
            if (existing.Any(c => c.Provider == provider && c.UserId == userId))
            {
                continue;
            }

            created.Add(New(provider, ConnectionScope.User, userId, userId, now, "{\"sample\":true}"));
        }

        foreach (var c in created)
        {
            db.Connections.Add(c);
            await ConnectionsModule.Schedule(db, c.Id, now, ct);
        }

        await db.SaveChangesAsync(ct);

        // The first sync now, so Today fills at once: the CRM first (who is a client), then the calendar, then the rest.
        var mine = await db.Connections.AsNoTracking().Where(c => c.IsSample && (c.UserId == userId || c.Id == crm.Id)).ToListAsync(ct);
        foreach (var c in mine.OrderBy(c => c.Provider == Providers.Twenty ? -1 : Array.IndexOf(PersonalProviders, c.Provider)))
        {
            // The CRM syncs again too: whoever just started owns some of the sample clients now.
            await sync.RunNowAsync(JobLease.SyncKey(c.Id), ct);
        }

        return [.. created.Select(c => c.Id)];
    }

    /// <summary>What <see cref="RemoveAsync"/> would delete, without deleting it.</summary>
    public async Task<SampleCounts> PreviewAsync(Guid userId, string? provider, bool admin, CancellationToken ct) =>
        await CountAsync(await PlanAsync(userId, provider, admin, ct), ct);

    /// <summary>
    /// Removes the person's sample sources (all, or one provider's) and everything they made. The shared sample CRM goes
    /// when nobody else still has sample sources, or on its own when an admin asks for "twenty".
    /// </summary>
    public async Task<SampleCounts> RemoveAsync(Guid userId, string? provider, bool admin, CancellationToken ct)
    {
        var plan = await PlanAsync(userId, provider, admin, ct);
        var counts = await CountAsync(plan, ct);
        if (plan.Connections.Count == 0)
        {
            return counts;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Notifications point at alerts, tasks and commitments by key.
        var alertIds = await db.Alerts.Where(a => (a.WorkItemId != null && plan.Tasks.Contains(a.WorkItemId.Value)) || (a.TriggerEventId != null && plan.Triggers.Contains(a.TriggerEventId.Value)))
            .Select(a => a.Id).ToListAsync(ct);
        var commitmentIds = await db.Commitments.Where(c => plan.Tasks.Contains(c.WorkItemId)).Select(c => c.Id).ToListAsync(ct);
        var checkInIds = await CheckInsAsync(plan, ct);
        var keys = alertIds.Select(id => $"alert:{id}")
            .Concat(plan.Tasks.SelectMany(id => new[] { $"mission:{id}", $"accept:{id}" }))
            .Concat(commitmentIds.Select(id => $"missed:{id}"))
            .Concat(checkInIds.Select(id => $"checkin:{id}")).ToList();
        await db.Notifications.Where(n => keys.Contains(n.Key)).ExecuteDeleteAsync(ct);
        await db.Alerts.Where(a => alertIds.Contains(a.Id)).ExecuteDeleteAsync(ct);
        // Check-ins about a sample task ("starting now?", or "running over?" with a sample task next) go with it.
        await db.CheckIns.Where(c => checkInIds.Contains(c.Id)).ExecuteDeleteAsync(ct);

        // Plan history the person wrote on a sample task is indexed for search; the task's own entry goes with the task below.
        var planEvents = await db.PlanEvents.Where(e => e.WorkItemId != null && plan.Tasks.Contains(e.WorkItemId.Value)).Select(e => e.Id).ToListAsync(ct);
        await db.SearchDocuments.Where(d => d.EntityType == SearchEntity.PlanEvent && planEvents.Contains(d.EntityId)).ExecuteDeleteAsync(ct);

        // Rules the person made from feedback on a sample item would quietly apply to their real sources later.
        await db.IntakeRules.Where(r => r.FromSignalId != null && plan.Signals.Contains(r.FromSignalId.Value)).ExecuteDeleteAsync(ct);

        // Tasks one by one, so the search index follows (blocks, history, commitments and time entries cascade).
        var tasks = await db.WorkItems.Where(w => plan.Tasks.Contains(w.Id)).ToListAsync(ct);
        db.WorkItems.RemoveRange(tasks);
        // A task that also came from a real source stays; only its sample sources go.
        await db.WorkItemSources.Where(s => s.SignalId != null && plan.Signals.Contains(s.SignalId.Value)).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);

        await db.TriggerEvents.Where(t => plan.Triggers.Contains(t.Id)).ExecuteDeleteAsync(ct);
        await db.IncomingSignals.Where(s => plan.Signals.Contains(s.Id)).ExecuteDeleteAsync(ct);
        await db.ExternalItems.Where(x => x.ConnectionId != null && plan.Connections.Contains(x.ConnectionId.Value)).ExecuteDeleteAsync(ct);
        if (plan.Crm is not null)
        {
            var companies = SampleCast.Companies.Select(c => c.Id).ToList();
            await db.ClientTierAssignments.Where(a => companies.Contains(a.CompanyExternalId)).ExecuteDeleteAsync(ct);
        }

        // Calendar events, CRM records, thread links and sync jobs cascade with their connection.
        await db.Connections.Where(c => plan.Connections.Contains(c.Id)).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
        // Most of it went in bulk, past the live interceptor: every page in the org reloads.
        if (await db.Users.Where(u => u.Id == userId).Select(u => (Guid?)u.OrgId).SingleOrDefaultAsync(ct) is { } org)
        {
            live.Changed(new LiveChange(org, [LiveTopics.Plan, LiveTopics.Incoming, LiveTopics.Attention, LiveTopics.Sources], null));
        }
        return counts;
    }

    // ---------- What belongs to sample data ----------

    private sealed record Plan(List<Guid> Connections, Guid? Crm, List<Guid> Signals, List<Guid> Triggers, List<Guid> Tasks);

    private async Task<Plan> PlanAsync(Guid userId, string? provider, bool admin, CancellationToken ct)
    {
        var samples = await db.Connections.AsNoTracking().Where(c => c.IsSample).Select(c => new { c.Id, c.Provider, c.UserId }).ToListAsync(ct);
        var connections = samples.Where(c => c.UserId == userId && (provider is null || c.Provider == provider)).Select(c => c.Id).ToList();
        var crm = samples.FirstOrDefault(c => c.Provider == Providers.Twenty && c.UserId == null);
        Guid? crmId = null;
        if (crm is not null)
        {
            var othersLeft = samples.Any(c => c.UserId is { } other && other != userId);
            var removeCrm = provider is null ? !othersLeft : provider == Providers.Twenty && admin;
            if (removeCrm)
            {
                crmId = crm.Id;
                connections.Add(crm.Id);
            }
        }

        var signals = await db.IncomingSignals.AsNoTracking().Where(s => s.ConnectionId != null && connections.Contains(s.ConnectionId.Value))
            .Select(s => new { s.Id, s.TriggerEventId, s.WorkItemId }).ToListAsync(ct);
        var signalIds = signals.Select(s => s.Id).ToList();
        var triggers = signals.Where(s => s.TriggerEventId != null).Select(s => s.TriggerEventId!.Value)
            .Concat(await db.TriggerThreads.AsNoTracking().Where(t => connections.Contains(t.ConnectionId)).Select(t => t.TriggerEventId).ToListAsync(ct))
            .Distinct().ToList();

        var candidates = signals.Where(s => s.WorkItemId != null).Select(s => s.WorkItemId!.Value)
            .Concat(await db.WorkItemSources.AsNoTracking().Where(s => s.SignalId != null && signalIds.Contains(s.SignalId.Value)).Select(s => s.WorkItemId).ToListAsync(ct))
            .Concat(await db.WorkItems.AsNoTracking().Where(w => w.TriggerEventId != null && triggers.Contains(w.TriggerEventId.Value)).Select(w => w.Id).ToListAsync(ct))
            .Distinct().ToList();
        // A task that also has a source outside sample data is the person's too: it stays.
        var shared = await db.WorkItemSources.AsNoTracking()
            .Where(s => candidates.Contains(s.WorkItemId) && (s.SignalId == null || !signalIds.Contains(s.SignalId.Value)))
            .Select(s => s.WorkItemId).Distinct().ToListAsync(ct);
        var tasks = candidates.Except(shared).ToList();
        return new Plan(connections, crmId, signalIds, triggers, tasks);
    }

    private async Task<SampleCounts> CountAsync(Plan plan, CancellationToken ct)
    {
        if (plan.Connections.Count == 0)
        {
            return new SampleCounts(0, 0, 0, 0, 0, 0, 0);
        }

        var meetings = await db.CalendarEvents.CountAsync(e => e.ConnectionId != null && plan.Connections.Contains(e.ConnectionId.Value), ct);
        var clients = await db.CrmRecords.CountAsync(r => plan.Connections.Contains(r.ConnectionId), ct);
        var alertIds = await db.Alerts.Where(a => (a.WorkItemId != null && plan.Tasks.Contains(a.WorkItemId.Value)) || (a.TriggerEventId != null && plan.Triggers.Contains(a.TriggerEventId.Value)))
            .Select(a => a.Id).ToListAsync(ct);
        var checkInIds = await CheckInsAsync(plan, ct);
        var keys = alertIds.Select(id => $"alert:{id}").Concat(plan.Tasks.SelectMany(id => new[] { $"mission:{id}", $"accept:{id}" }))
            .Concat(checkInIds.Select(id => $"checkin:{id}")).ToList();
        var notifications = await db.Notifications.CountAsync(n => keys.Contains(n.Key), ct);
        return new SampleCounts(plan.Connections.Count, plan.Signals.Count, plan.Tasks.Count, meetings, clients, alertIds.Count, notifications);
    }

    /// <summary>The check-ins about a sample task, or with one as the next task.</summary>
    private Task<List<Guid>> CheckInsAsync(Plan plan, CancellationToken ct) =>
        db.CheckIns.Where(c => plan.Tasks.Contains(c.WorkItemId) || (c.NextWorkItemId != null && plan.Tasks.Contains(c.NextWorkItemId.Value)))
            .Select(c => c.Id).ToListAsync(ct);

    private Connection New(string provider, ConnectionScope scope, Guid? userId, Guid by, DateTimeOffset now, string credentials) => new()
    {
        Provider = provider,
        Scope = scope,
        UserId = userId,
        ConnectedById = by,
        DisplayName = Names[provider],
        CredentialsCiphertext = protector.Protect(credentials),
        ConnectedAt = now,
        IsSample = true,
        // The sample calendar and mailbox are one account of their own, named apart from any real one; never private.
        Label = provider is Providers.Gmail or Providers.GoogleCalendar ? SampleLabel : null,
    };

    /// <summary>The account label of the sample calendar and mailbox, shown beside a real account's "Work" or "Personal".</summary>
    public const string SampleLabel = "Sample";
}
