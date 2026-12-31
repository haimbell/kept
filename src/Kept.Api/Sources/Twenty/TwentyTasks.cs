using System.Globalization;
using System.Text.Json;
using Kept.Api.Intake;
using Kept.Api.Sources.Policies;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Twenty;

/// <summary>
/// What the Twenty connection's cursor keeps between runs: when companies and people were last read (they are re-read
/// on the slower CRM interval) and what the last tasks read found, for the Connections screen.
/// </summary>
/// <param name="CrmAt">The last full read of companies, people and members; null: due now.</param>
/// <param name="OpenTasks">Open tasks (to do, in progress or no status) the last read found, assigned or not.</param>
/// <param name="AssignedTasks">Of those, the ones assigned to someone in Kept (each became that person's work).</param>
/// <param name="TasksAt">When tasks were last read.</param>
/// <param name="TasksError">Why the last tasks read failed; the client sync still ran.</param>
/// <param name="WaitingTickets">Support tickets on us the last read found (<see cref="TwentyTickets"/>); null: the workspace has none.</param>
/// <param name="TicketsError">Why the last tickets read failed; the tasks still came through.</param>
public sealed record TwentySyncState(DateTimeOffset? CrmAt = null, int? OpenTasks = null, int? AssignedTasks = null, DateTimeOffset? TasksAt = null, string? TasksError = null,
    int? WaitingTickets = null, string? TicketsError = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The stored cursor; anything unreadable (an older cursor, none) means "read everything now".</summary>
    public static TwentySyncState Parse(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor) || !cursor.TrimStart().StartsWith('{'))
        {
            return new TwentySyncState();
        }

        try
        {
            return JsonSerializer.Deserialize<TwentySyncState>(cursor, Json) ?? new TwentySyncState();
        }
        catch (JsonException)
        {
            return new TwentySyncState();
        }
    }
}

/// <summary>
/// Twenty tasks, org-level and read-only: each open task assigned to a workspace member whose email is a Kept user's
/// becomes a signal for that person, through the same intake as every other source. The due date is the deadline, the
/// linked company (directly, or through a linked person) names the client and its tier, and the link opens the task in
/// Twenty. When a task Kept reported is no longer open and assigned to that person (done, deleted, reassigned,
/// unassigned) its signal is resolved in the source and Kept suggests done. Nothing is ever written to Twenty.
/// </summary>
/// <remarks>
/// Fields as Twenty's REST API returns them (checked against a live workspace through Twenty's own tools, not
/// against this HTTP client): <c>title</c>, <c>bodyV2.markdown</c>, <c>dueAt</c>, <c>status</c> (TODO, IN_PROGRESS,
/// DONE or null), <c>assigneeId</c> (a workspace member), <c>createdBy.workspaceMemberId</c>/<c>name</c>,
/// <c>createdAt</c>, <c>updatedAt</c>, and with <c>depth=1</c> its <c>taskTargets</c>, each with
/// <c>targetCompanyId</c>/<c>targetPersonId</c> (<c>companyId</c>/<c>personId</c> in older Twenty versions).
/// </remarks>
public sealed class TwentyTasks(ITwentyClient twenty, KeptDbContext db) : ISignalConnector
{
    /// <summary>Stops a runaway paging loop; at 60 a page, 12,000 open tasks.</summary>
    public const int MaxPages = 200;

    /// <summary>Open tasks only: done ones are never read again. Status may be empty on tasks made outside the board.</summary>
    public const string OpenQuery = "depth=1&filter=" + "or(status[is]:NULL,status[neq]:DONE)";

    public const string IdPrefix = "task:";

    /// <summary>Tickets that left "on us" read one by one in a run (to see why); any more wait for the next run.</summary>
    public const int MaxTicketReads = 50;

    public string Provider => Providers.Twenty;

    public async Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        var settings = TwentySettings.FromJson(pull.Session.Credentials);
        var state = TwentySyncState.Parse(pull.Session.Cursor);

        var members = (await TwentyConnector.AllAsync(twenty, settings, "workspaceMembers", ct)).Records
            .Select(m => (Id: Str(m, "id")!, Email: Str(m, "userEmail")?.Trim().ToLowerInvariant(), Name: MemberName(m)))
            .ToDictionary(m => m.Id);
        var orgId = db.CurrentOrgId;
        var users = await db.Users.AsNoTracking().Where(u => u.OrgId == orgId && u.Email != null).Select(u => new { u.Id, u.Email }).ToListAsync(ct);
        var userByEmail = users.GroupBy(u => u.Email!.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Id);
        Guid? UserOf(string? memberId) =>
            memberId is not null && members.TryGetValue(memberId, out var m) && m.Email is { } e && userByEmail.TryGetValue(e, out var uid) ? uid : null;

        var (tasks, complete) = await TwentyConnector.AllAsync(twenty, settings, "tasks", ct, OpenQuery, MaxPages);
        var open = tasks.Where(t => Str(t, "status") is not "DONE" && Str(t, "deletedAt") is null).ToList();

        var clients = await Clients.LoadAsync(db, pull.ConnectionId, ct);
        var signals = new List<Signal>();
        var current = new HashSet<(string, Guid?)>();
        foreach (var task in open)
        {
            if (UserOf(Str(task, "assigneeId")) is not { } userId)
            {
                continue; // Unassigned, or assigned to someone who isn't in Kept.
            }

            var id = Str(task, "id")!;
            current.Add((IdPrefix + id, userId));
            var creatorId = task.TryGetProperty("createdBy", out var by) && by.ValueKind == JsonValueKind.Object ? Str(by, "workspaceMemberId") : null;
            var creatorName = by.ValueKind == JsonValueKind.Object ? Str(by, "name") : null;
            SignalActor? actor = creatorId is not null && creatorId != Str(task, "assigneeId") && (creatorName ?? members.GetValueOrDefault(creatorId).Name) is { Length: > 0 } name
                ? new SignalActor(name, members.GetValueOrDefault(creatorId).Email)
                : null;
            signals.Add(ToSignal(task, id, userId, settings, clients.For(Targets(task)), actor));
        }

        var assigned = current.Count;

        // Support tickets on us, for their owners in Kept. One nobody has owned for two working days is a task
        // for whoever connected Twenty: give it an owner.
        int? waiting = null;
        string? ticketsError = null;
        var ticketsComplete = false;
        var ticketsOnUs = new HashSet<string>();
        try
        {
            if (await TwentyTickets.ReadAsync(twenty, settings, ct) is var (tickets, ticketsDone))
            {
                ticketsComplete = ticketsDone;
                waiting = tickets.Count;
                ticketsOnUs.UnionWith(tickets.Select(t => Str(t, "id")!));
                var assigner = await db.Connections.AsNoTracking().Where(c => c.Id == pull.ConnectionId).Select(c => (Guid?)c.ConnectedById).SingleOrDefaultAsync(ct);
                var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == orgId, ct);
                var week = org.Week();
                var zone = PolicyPeople.Zone(org.TimeZone);
                // Each owner's stretch on a ticket still running: it carries on through their interim replies.
                var ongoing = (await db.IncomingSignals.AsNoTracking()
                        .Where(s => s.Provider == Providers.Twenty && s.ConnectionId == pull.ConnectionId && !s.ResolvedInSource && s.ExternalId.StartsWith(TwentyTickets.IdPrefix))
                        .Select(s => new { s.UserId, s.ExternalId })
                        .ToListAsync(ct))
                    .GroupBy(s => (s.UserId, Record: TwentyTickets.RecordId(s.ExternalId)))
                    .ToDictionary(g => g.Key, g => g.Max(s => s.ExternalId)!);
                foreach (var ticket in tickets)
                {
                    List<string> companies = Str(ticket, "companyId") is { } c ? [c] : [];
                    List<string> people = Str(ticket, "personId") is { } p ? [p] : [];
                    if (UserOf(Str(ticket, "ownerId")) is not { } owner)
                    {
                        var due = TwentyTickets.UnownedDueAt(TwentyTickets.Opened(ticket), week, zone);
                        if (Str(ticket, "ownerId") is null && assigner is { } a && pull.Now >= due)
                        {
                            var assign = TwentyTickets.ToAssignSignal(ticket, a, settings, clients.For((companies, people)), due);
                            current.Add((assign.ExternalId, assign.UserId));
                            signals.Add(assign);
                        }

                        continue;
                    }

                    var signal = TwentyTickets.ToSignal(ticket, owner, settings, clients.For((companies, people)),
                        ongoing.GetValueOrDefault(((Guid?)owner, Str(ticket, "id")!)));
                    current.Add((signal.ExternalId, signal.UserId));
                    signals.Add(signal);

                    // On us again: the last round's "done in Twenty?" no longer holds for the work it joins.
                    var round = TwentyTickets.IdPrefix + Str(ticket, "id") + ":";
                    await db.IncomingSignals
                        .Where(s => s.Provider == Providers.Twenty && s.UserId == owner && s.SuggestDone && s.ExternalId.StartsWith(round) && s.ExternalId != signal.ExternalId)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.SuggestDone, false), ct);

                    // Someone else's move until now (pending, on hold): its waiting task is planned again, and the
                    // customer's new message joins it.
                    var roundTasks = db.WorkItemSources.Where(s => s.Provider == Providers.Twenty && s.ExternalId.StartsWith(round)).Select(s => s.WorkItemId);
                    foreach (var waitingTask in await db.WorkItems.Where(w => w.OwnerId == owner && w.Status == WorkStatus.Waiting && w.WaitingUntil == null && roundTasks.Contains(w.Id)).ToListAsync(ct))
                    {
                        waitingTask.Status = WorkStatus.Open;
                        waitingTask.UpdatedAt = pull.Now;
                        db.PlanEvents.Add(new PlanEvent { OrgId = waitingTask.OrgId, WorkItemId = waitingTask.Id, UserId = owner, Kind = PlanEventKind.Reopened, Reason = "On us again in Twenty", At = pull.Now });
                        await db.SaveChangesAsync(ct);
                    }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            ticketsError = e is HttpRequestException { StatusCode: { } code } ? $"HTTP {(int)code}" : e.GetType().Name;
        }

        // Reported before, not open and theirs now: done, deleted or reassigned in Twenty; a ticket no longer on us,
        // or now someone else's. Only from a complete read.
        var known = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.Provider == Providers.Twenty && s.ConnectionId == pull.ConnectionId && !s.ResolvedInSource
                        && (s.ExternalId.StartsWith(IdPrefix) || s.ExternalId.StartsWith(TwentyTickets.IdPrefix) || s.ExternalId.StartsWith(TwentyTickets.AssignPrefix)))
            .ToListAsync(ct);
        var left = new Dictionary<string, JsonElement?>();
        foreach (var k in known.Where(k => !current.Contains((k.ExternalId, k.UserId))))
        {
            if (!(k.ExternalId.StartsWith(IdPrefix, StringComparison.Ordinal) ? complete : ticketsComplete))
            {
                continue;
            }

            var resolved = IntakeService.ToSignal(k) with { ResolvedInSource = true, ResolvedAt = pull.Now };
            var record = k.ExternalId.StartsWith(TwentyTickets.IdPrefix, StringComparison.Ordinal) ? TwentyTickets.RecordId(k.ExternalId) : null;
            // A ticket's stretch whose ticket isn't on us any more: read that one ticket to see why it left. Still the
            // owner's and someone else's move now (pending, on hold, with the developers, solved): their work is done,
            // at the time it left. Deleted, or now someone else's (or nobody's): Kept suggests done, as before.
            // On us again since the list was read: left for the next read.
            if (record is not null && !ticketsOnUs.Contains(record))
            {
                if (!left.TryGetValue(record, out var ticket))
                {
                    if (left.Count >= MaxTicketReads)
                    {
                        continue; // The rest on the next read.
                    }

                    ticket = left[record] = await ReadTicketAsync(settings, record, ct);
                }

                if (ticket is { } t && Str(t, "deletedAt") is null && UserOf(Str(t, "ownerId")) is { } owner && owner == k.UserId)
                {
                    // Re-triaged as spam: it was never work, so it is dropped, not done.
                    if (TwentyTickets.Spam(t))
                    {
                        signals.Add(resolved with { DroppedInSource = true });
                        continue;
                    }

                    if (TwentyTickets.OnUs(t))
                    {
                        continue;
                    }

                    // When the stretch began (its id says; interim replies moved its activity on): the done block starts no earlier.
                    var began = TwentyTickets.Began(k.ExternalId) ?? k.LastActivityAt ?? k.OccurredAt;
                    resolved = resolved with { SettledInSource = true, ResolvedAt = TwentyTickets.LeftAt(t, began, pull.Now), LastActivityAt = began };
                }
            }

            signals.Add(resolved);
        }

        pull.Session.Cursor = (state with { OpenTasks = open.Count, AssignedTasks = assigned, TasksAt = pull.Now, TasksError = null, WaitingTickets = waiting, TicketsError = ticketsError }).ToJson();
        return signals;
    }

    /// <summary>One ticket, read on its own; null when it is gone or can't be read (then Kept suggests done, as for a deleted one).</summary>
    private async Task<JsonElement?> ReadTicketAsync(TwentySettings settings, string record, CancellationToken ct)
    {
        try
        {
            return await twenty.GetAsync(settings, TwentyTickets.ObjectName, record, ct);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>One task as a signal for its assignee: "Send the renewal quote · Brightpath", due when Twenty says.</summary>
    public static Signal ToSignal(JsonElement task, string id, Guid userId, TwentySettings settings, Client? client, SignalActor? actor)
    {
        var title = Str(task, "title") is { Length: > 0 } t ? t.Trim() : "Untitled task";
        var body = task.TryGetProperty("bodyV2", out var b) && b.ValueKind == JsonValueKind.Object ? Str(b, "markdown") : Str(task, "body");
        var excerpt = string.IsNullOrWhiteSpace(body) ? null : IntakeRules.Clip(body.ReplaceLineEndings(" "), 160);
        var who = client is null ? null : client.Tier is { Length: > 0 } tier ? $"{client.Name} ({tier})" : client.Name;
        var hints = new Dictionary<string, string> { [SignalHints.Tag] = "crm task" };
        if (client is not null)
        {
            hints[SignalHints.Company] = client.Name;
            if (client.Tier is { Length: > 0 } clientTier) hints[SignalHints.Tier] = clientTier;
        }

        var created = Date(task, "createdAt") ?? DateTimeOffset.UnixEpoch;
        return new Signal
        {
            UserId = userId,
            Provider = Providers.Twenty,
            Kind = SignalKind.ActionItem,
            ExternalId = IdPrefix + id,
            ThreadId = "twenty:task:" + id,
            Url = settings.RecordUrl("task", id),
            Title = IntakeRules.Clip(title, 300),
            ActionTitle = IntakeRules.Clip(client is null ? title : $"{title} · {client.Name}", 300),
            Snippet = string.Join(" · ", new[] { "Task in Twenty", who, Str(task, "status") == "IN_PROGRESS" ? "in progress" : null, excerpt }.OfType<string>()),
            Actor = actor,
            Channel = client?.Name,
            OccurredAt = created,
            LastActivityAt = Date(task, "updatedAt") is { } u && u > created ? u : created,
            DueAt = Date(task, "dueAt"),
            Hints = hints,
        };
    }

    /// <summary>The companies and people a task is linked to, in Twenty's newer and older field names.</summary>
    private static (List<string> Companies, List<string> People) Targets(JsonElement task)
    {
        var companies = new List<string>();
        var people = new List<string>();
        if (task.TryGetProperty("taskTargets", out var targets) && targets.ValueKind == JsonValueKind.Array)
        {
            foreach (var target in targets.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
            {
                if ((Str(target, "targetCompanyId") ?? Str(target, "companyId")) is { } c) companies.Add(c);
                if ((Str(target, "targetPersonId") ?? Str(target, "personId")) is { } p) people.Add(p);
            }
        }

        return (companies, people);
    }

    /// <summary>A client as a task names it: the company and its tier, the way the rest of Kept ranks it.</summary>
    public sealed record Client(string ExternalId, string Name, string? Tier);

    /// <summary>The synced CRM records of this connection, the tier picks in Kept and the domain rules.</summary>
    private sealed class Clients
    {
        private Dictionary<string, CrmRecord> _companies = [];
        private Dictionary<string, CrmRecord> _people = [];
        private Dictionary<string, string> _picks = [];
        private List<ClientTierRule> _rules = [];

        public static async Task<Clients> LoadAsync(KeptDbContext db, Guid connectionId, CancellationToken ct)
        {
            var crm = await db.CrmRecords.AsNoTracking().Where(r => r.ConnectionId == connectionId).ToListAsync(ct);
            return new Clients
            {
                _companies = crm.Where(r => r.Kind == CrmRecordKind.Company).DistinctBy(r => r.ExternalId).ToDictionary(r => r.ExternalId),
                _people = crm.Where(r => r.Kind == CrmRecordKind.Person).DistinctBy(r => r.ExternalId).ToDictionary(r => r.ExternalId),
                _picks = await db.ClientTierAssignments.AsNoTracking().ToDictionaryAsync(a => a.CompanyExternalId, a => a.Tier, ct),
                _rules = await db.ClientTierRules.AsNoTracking().ToListAsync(ct),
            };
        }

        /// <summary>The first linked company Kept knows, else the company of the first linked person; null: no client.</summary>
        public Client? For((List<string> Companies, List<string> People) targets)
        {
            var company = targets.Companies.Select(c => _companies.GetValueOrDefault(c)).FirstOrDefault(c => c is not null);
            var person = company is null ? targets.People.Select(p => _people.GetValueOrDefault(p)).FirstOrDefault(p => p is not null) : null;
            company ??= person?.CompanyExternalId is { } cid ? _companies.GetValueOrDefault(cid) : null;
            if (company is null)
            {
                return null;
            }

            var rule = company.Domain is { } d ? ClientTiers.RuleTier("x@" + d, _rules) : null;
            var (tier, _) = ClientTiers.Pick(_picks.GetValueOrDefault(company.ExternalId), person?.Tier ?? company.Tier, rule);
            return new Client(company.ExternalId, company.Name, tier);
        }
    }

    private static string? MemberName(JsonElement m) =>
        m.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.Object ? $"{Str(n, "firstName")} {Str(n, "lastName")}".Trim() is { Length: > 0 } s ? s : null : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
