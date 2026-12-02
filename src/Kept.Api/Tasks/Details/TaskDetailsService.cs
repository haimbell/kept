using Kept.Api.Platform;
using Kept.Api.Sources;
using Kept.Api.Sources.Policies;
using Kept.Api.Sources.Twenty;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kept.Api.Tasks.Details;

/// <summary>The client a task is about: from the CRM record it links to, else its sender's company.</summary>
/// <param name="TierSource">Where the tier came from: kept (chosen in Kept), crm (the CRM's field), rule (a domain rule).</param>
/// <param name="LastContactAt">The latest email from this client Kept saw (any of the org's tracked threads); null when Kept saw none.</param>
/// <param name="Url">The record in the CRM, when the CRM knows the client.</param>
public sealed record TaskClientDto(string Name, string? Domain, string? Tier, TierSource TierSource, string? OwnerName, DateTimeOffset? LastContactAt, string? Url, string? Contact);

/// <summary>A link from the task to where it lives. Provider picks the icon (gmail, slack, github, jira, twenty, confluence, link…).</summary>
public sealed record TaskLinkDto(string Provider, string Label, string Url);

/// <summary>Someone involved. Role: from (sent it), requester (asked for it in Kept), assignee, waiting (waits on the answer), owner (client account owner).</summary>
public sealed record TaskPersonDto(string Role, string Name, string? Detail);

/// <summary>The task panel's Client, Links and People: all from what Kept already keeps, no source is called.
/// DetailsAvailable: the caller owns it and it has a source, so GET .../details has something to show.</summary>
public sealed record TaskExtrasDto(TaskClientDto? Client, IReadOnlyList<TaskLinkDto> Links, IReadOnlyList<TaskPersonDto> People, bool DetailsAvailable);

/// <summary>
/// The task panel's details. <see cref="ExtrasAsync"/> builds Client, Links and People from stored rows.
/// <see cref="ReadAsync"/> reads each source item live with the task owner's own connection (owner only), clipped,
/// cached in memory for two minutes and never written anywhere. A source that fails keeps the line Kept stored.
/// </summary>
public sealed class TaskDetailsService(
    KeptDbContext db,
    ClientResolver clients,
    ISecretProtector protector,
    IEnumerable<ISourceDetails> readers,
    IMemoryCache cache,
    TimeProvider clock,
    ILogger<TaskDetailsService> log)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan FailedCacheFor = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(8);

    // ---------- Stored: Client, Links, People ----------

    public async Task<TaskExtrasDto> ExtrasAsync(Actor me, WorkItem item, CancellationToken ct)
    {
        var mine = item.OwnerId == me.Id;
        var hidden = await OthersPrivateAsync(me, ct);
        var refs = await RefsAsync(item, mine, ct, hidden);
        var external = item.ExternalItemId is { } x ? await db.ExternalItems.AsNoTracking().SingleOrDefaultAsync(e => e.Id == x, ct) : null;
        var trigger = item.TriggerEventId is { } tid ? await db.TriggerEvents.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tid, ct) : null;
        var threads = item.TriggerEventId is { } t2
            ? await db.TriggerThreads.AsNoTracking().Where(t => t.TriggerEventId == t2 && !hidden.Contains(t.ConnectionId)).OrderBy(t => t.LastInboundAt).ToListAsync(ct)
            : [];
        var twentyApp = await TwentyAppUrlAsync(ct);

        // Links: every place it lives, once each.
        var links = new List<TaskLinkDto>();
        void Link(string provider, string? label, string? url)
        {
            if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || links.Any(l => l.Url == url))
            {
                return;
            }

            links.Add(new TaskLinkDto(provider, string.IsNullOrWhiteSpace(label) ? uri.Host : label.Trim(), url));
        }

        foreach (var r in refs)
        {
            Link(r.Provider, r.Title, r.Url);
        }

        if (trigger?.Url is { } turl)
        {
            Link(trigger.Source switch { TriggerSource.Slack => SignalProviders.Slack, TriggerSource.Webhook => SignalProviders.Webhook, _ => Providers.Gmail }, trigger.Summary, turl);
        }

        Link("link", null, item.SourceUrl);

        // Client: the CRM record the task links to, else the sender's company.
        await clients.LoadAsync(ct);
        var senders = threads.Select(t => (Email: t.SenderEmail, Name: t.SenderName))
            .Concat(mine ? refs.Where(r => r.FromEmail is not null).Select(r => (Email: r.FromEmail!, Name: r.From)) : [])
            .Where(s => !clients.IsOurs(s.Email)).ToList();
        CrmRecord? company = null;
        if (external is { Provider: Providers.Twenty })
        {
            company = await db.CrmRecords.AsNoTracking().FirstOrDefaultAsync(c => c.Kind == CrmRecordKind.Company && c.ExternalId == external.ExternalId, ct);
        }

        var sender = senders.FirstOrDefault(s => clients.CompanyOf(s.Email) is not null);
        sender = sender.Email is null ? senders.FirstOrDefault() : sender;
        company ??= sender.Email is { } se ? clients.CompanyOf(se) : null;
        var match = sender.Email is { } email ? clients.Resolve(email) : null;

        TaskClientDto? client = null;
        if (company is not null || match is { IsClient: true })
        {
            var picked = company is null ? null : await db.ClientTierAssignments.AsNoTracking().Where(a => a.CompanyExternalId == company.ExternalId).Select(a => a.Tier).FirstOrDefaultAsync(ct);
            var (tier, source) = match is not null ? (match.Tier, match.TierSource)
                : picked is not null ? (picked, TierSource.Kept)
                : company?.Tier is { } crmTier ? (crmTier, TierSource.Crm) : (null, TierSource.None);
            tier ??= trigger?.ClientTier;
            var ownerId = company?.OwnerUserId ?? match?.CrmOwnerId;
            var ownerName = ownerId is { } o ? await db.Users.AsNoTracking().Where(u => u.Id == o).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) : null;
            var domain = company?.Domain ?? (sender.Email is { } d ? d[(d.LastIndexOf('@') + 1)..] : null);
            client = new TaskClientDto(
                company?.Name ?? match?.Company ?? domain ?? "",
                domain, tier, source, ownerName,
                await LastContactAsync(company, domain, hidden, ct),
                company is not null && (twentyApp ?? await LinkedTwentyAppUrlAsync(ct)) is { } crmApp ? TwentyLinks.Record(crmApp, "company", company.ExternalId) : null,
                sender.Email is { } c ? (sender.Name is { Length: > 0 } n ? $"{n} <{c}>" : c) : null);
            if (client.Url is { } crmUrl)
            {
                Link(Providers.Twenty, client.Name, crmUrl);
            }
        }
        else if (external is { Provider: Providers.Twenty })
        {
            Link(Providers.Twenty, external.Title, external.Url);
        }

        if (external is not null && external.Provider != Providers.Twenty)
        {
            Link(external.Provider, $"{external.ExternalId} · {external.Title}".Trim(' ', '·'), external.Url);
        }

        // People: who sent it, who asked for it in Kept, who does it, who waits.
        var people = new List<TaskPersonDto>();
        void Person(string role, string? name, string? detail = null)
        {
            if (!string.IsNullOrWhiteSpace(name) && !people.Any(p => p.Role == role && p.Name == name))
            {
                people.Add(new TaskPersonDto(role, name.Trim(), detail));
            }
        }

        foreach (var s in threads)
        {
            Person("from", s.SenderName ?? s.SenderEmail, s.SenderName is null ? null : s.SenderEmail);
        }

        if (mine)
        {
            foreach (var r in refs.Where(r => r.From is not null))
            {
                Person("from", r.From, r.FromEmail ?? r.Channel);
            }
        }

        var userIds = new[] { item.OwnerId, item.CreatedById }.OfType<Guid>().Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        if (item.CreatedById != item.OwnerId && names.TryGetValue(item.CreatedById, out var requester))
        {
            Person("requester", requester);
        }

        if (item.OwnerId is { } owner && names.TryGetValue(owner, out var assignee))
        {
            Person("assignee", assignee);
        }

        // A client email or a Slack message waits on the answer: the sender is who is waiting.
        if (trigger is { ResolvedAt: null } && item.Status == WorkStatus.Open)
        {
            foreach (var p in people.Where(p => p.Role == "from").ToList())
            {
                Person("waiting", p.Name, p.Detail);
            }
        }

        if (client?.OwnerName is { } accountOwner && !people.Any(p => p.Role == "assignee" && p.Name == accountOwner))
        {
            Person("owner", accountOwner);
        }

        // The owner gets a "What" for every source: read live where a connection can, else the line Kept keeps.
        var readable = mine && refs.Count > 0;
        return new TaskExtrasDto(client, links, people, readable);
    }

    /// <summary>
    /// Other people's Private connections (a personal Gmail): nothing seen through them shows to anyone else, not even
    /// as a sender's name or a "last email" date on a task that isn't private.
    /// </summary>
    private async Task<List<Guid>> OthersPrivateAsync(Actor me, CancellationToken ct) =>
        await db.Connections.AsNoTracking().Where(c => c.Private && c.UserId != me.Id).Select(c => c.Id).ToListAsync(ct);

    /// <summary>The latest email from this client in the org's tracked threads or signals, leaving out other people's Private accounts.</summary>
    private async Task<DateTimeOffset?> LastContactAsync(CrmRecord? company, string? domain, List<Guid> hidden, CancellationToken ct)
    {
        var domains = new List<string>();
        if (domain is not null) domains.Add(domain.ToLowerInvariant());
        if (company is not null)
        {
            var contacts = await db.CrmRecords.AsNoTracking().Where(r => r.Kind == CrmRecordKind.Person && r.CompanyExternalId == company.ExternalId).Select(r => r.Emails).ToListAsync(ct);
            domains.AddRange(contacts.SelectMany(e => e).Select(e => e[(e.LastIndexOf('@') + 1)..]).Where(d => !clients.OrgDomains.Contains(d)));
        }

        var ends = domains.Distinct().Select(d => "@" + d).ToList();
        if (ends.Count == 0)
        {
            return null;
        }

        var since = clock.GetUtcNow().AddDays(-180);
        var threads = await db.TriggerThreads.AsNoTracking().Where(t => t.LastInboundAt >= since && !hidden.Contains(t.ConnectionId))
            .Select(t => new { t.SenderEmail, t.LastInboundAt }).ToListAsync(ct);
        var signals = await db.IncomingSignals.AsNoTracking()
            .Where(s => s.ActorKey != null && s.OccurredAt >= since && (s.Provider == Providers.Gmail || s.Provider == SignalProviders.SharedGmail)
                && (s.ConnectionId == null || !hidden.Contains(s.ConnectionId.Value)))
            .Select(s => new { s.ActorKey, s.OccurredAt }).ToListAsync(ct);
        bool Theirs(string email) => ends.Any(e => email.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        return threads.Where(t => Theirs(t.SenderEmail)).Select(t => (DateTimeOffset?)t.LastInboundAt)
            .Concat(signals.Where(s => Theirs(s.ActorKey!)).Select(s => (DateTimeOffset?)s.OccurredAt))
            .Max();
    }

    /// <summary>
    /// Without a readable key (a demo, a key that can't be decrypted), the address from a Twenty record a task already
    /// links to: "https://crm.example.com/object/company/…" gives "https://crm.example.com".
    /// </summary>
    private async Task<string?> LinkedTwentyAppUrlAsync(CancellationToken ct)
    {
        var url = await db.ExternalItems.AsNoTracking().Where(e => e.Provider == Providers.Twenty).Select(e => e.Url).FirstOrDefaultAsync(ct);
        var at = url?.IndexOf("/object/", StringComparison.Ordinal) ?? -1;
        return at > 0 ? url![..at] : null;
    }

    /// <summary>Where the connected Twenty opens for people (<see cref="TwentySettings.AppUrl"/>); null without a readable connection.</summary>
    private async Task<string?> TwentyAppUrlAsync(CancellationToken ct)
    {
        var cipher = await db.Connections.AsNoTracking().Where(c => c.Provider == Providers.Twenty && c.Status != ConnectionStatus.Disconnected)
            .OrderBy(c => c.IsSample).Select(c => c.CredentialsCiphertext).FirstOrDefaultAsync(ct);
        if (cipher is null)
        {
            return null;
        }

        try
        {
            return TwentySettings.FromJson(protector.Unprotect(cipher)).AppUrl;
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // ---------- Live: What ----------

    /// <summary>Owner only: it reads with their connections. Null when the caller isn't the owner.</summary>
    public async Task<TaskDetailsDto?> ReadAsync(Actor me, WorkItem item, CancellationToken ct)
    {
        if (item.OwnerId != me.Id)
        {
            return null;
        }

        var key = $"task-details:{me.Id}:{item.Id}";
        if (cache.TryGetValue(key, out TaskDetailsDto? hit) && hit is not null)
        {
            return hit;
        }

        var refs = await RefsAsync(item, mine: true, ct, await OthersPrivateAsync(me, ct));
        var connectionIds = refs.Select(r => r.ConnectionId).OfType<Guid>().Distinct().ToList();
        // A person's own connections, or the org's (shared inbox, CRM); never another person's.
        var connections = await db.Connections.AsNoTracking()
            .Where(c => connectionIds.Contains(c.Id) && c.Status != ConnectionStatus.Disconnected && (c.UserId == me.Id || c.Scope == ConnectionScope.Org))
            .ToDictionaryAsync(c => c.Id, ct);

        var results = new List<SourceContentDto>();
        foreach (var r in refs.Take(6))
        {
            results.Add(await ReadOneAsync(r, r.ConnectionId is { } cid ? connections.GetValueOrDefault(cid) : null, ct));
        }

        var dto = new TaskDetailsDto(item.Id, clock.GetUtcNow(), results);
        cache.Set(key, dto, results.Any(r => r.Status == "failed") ? FailedCacheFor : CacheFor);
        return dto;
    }

    private async Task<SourceContentDto> ReadOneAsync(Ref r, Connection? connection, CancellationToken ct)
    {
        var stored = Stored(r, "stored");
        var reader = connection is null ? null : readers.FirstOrDefault(x => x.Providers.Contains(connection.Provider));
        // A sample source has nothing live behind it: what it stored is all there is.
        if (reader is null || connection is { IsSample: true } || connection?.CredentialsCiphertext is not { } cipher)
        {
            // Nothing to read with (Jira, a webhook, a connection without a token): what Kept kept.
            return stored;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadTimeout);
        try
        {
            var session = new ConnectorSession(protector.Unprotect(cipher), connection.SyncCursor);
            var live = await reader.ReadAsync(r.Source, session, timeout.Token);
            if (session.CredentialsChanged)
            {
                await SaveCredentialsAsync(connection.Id, session.Credentials, ct);
            }

            return live ?? Stored(r, "failed");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Outside failures stay outside: the panel says "couldn't load from X, open it there".
            log.LogInformation("Task details: {Provider} read failed ({Error})", connection.Provider, e.GetType().Name);
            return Stored(r, "failed");
        }
    }

    private async Task SaveCredentialsAsync(Guid connectionId, string json, CancellationToken ct)
    {
        var tracked = await db.Connections.FindAsync([connectionId], ct);
        if (tracked is not null)
        {
            tracked.CredentialsCiphertext = protector.Protect(json);
            await db.SaveChangesAsync(ct);
        }
    }

    private static SourceContentDto Stored(Ref r, string status) => new(
        r.Provider, KindOf(r), status, r.Title, r.Source.State, r.From is { } f && r.FromEmail is { } e && f != e ? $"{f} <{e}>" : r.From ?? r.FromEmail, r.Source.At,
        r.Source.Snippet, r.Url, r.Channel);

    private static string KindOf(Ref r) => r.Provider switch
    {
        Providers.Gmail or SignalProviders.SharedGmail => "email",
        SignalProviders.Slack => "message",
        SignalProviders.GitHub => r.Url?.Contains("/pull/", StringComparison.Ordinal) == true ? "pullRequest" : "issue",
        SignalProviders.Confluence => r.Source.ExternalId.StartsWith("task:", StringComparison.Ordinal) ? "task" : "page",
        SignalProviders.Jira => "ticket",
        Providers.Twenty => r.Source.ExternalId.StartsWith(TwentyTasks.IdPrefix, StringComparison.Ordinal) ? "task"
            : r.Source.ExternalId.StartsWith(TwentyTickets.IdPrefix, StringComparison.Ordinal) || r.Source.ExternalId.StartsWith(TwentyTickets.AssignPrefix, StringComparison.Ordinal) ? "ticket"
            : "company",
        _ => "link",
    };

    /// <summary>A source item with the stored sender split into name and email.</summary>
    private sealed record Ref(SourceRef Source, string? FromEmail)
    {
        public string Provider => Source.Provider;
        public string? Title => Source.Title;
        public string? Url => Source.Url;
        public Guid? ConnectionId => Source.ConnectionId;
        public string? From => Source.From;
        public string? Channel => Source.Channel;
    }

    /// <summary>
    /// Every source item the task points to. Signals are the person's own: another viewer (a manager) only gets the
    /// items that aren't signals (the linked issue, the policy's thread).
    /// </summary>
    private async Task<List<Ref>> RefsAsync(WorkItem item, bool mine, CancellationToken ct, List<Guid> hidden)
    {
        var refs = new List<Ref>();
        if (mine)
        {
            var rows = await (from s in db.WorkItemSources.AsNoTracking()
                              where s.WorkItemId == item.Id
                              join sig in db.IncomingSignals.AsNoTracking() on s.SignalId equals sig.Id into joined
                              from sig in joined.DefaultIfEmpty()
                              orderby s.AddedAt
                              select new { s, sig }).ToListAsync(ct);
            foreach (var x in rows)
            {
                refs.Add(new Ref(new SourceRef(x.s.Provider, x.s.ExternalId, x.s.ThreadId, x.s.Url, x.s.Title ?? x.sig?.Title, x.sig?.ConnectionId,
                    x.sig?.Snippet, x.sig?.ActorName, x.sig?.OccurredAt, x.sig?.Channel, x.sig?.ResolvedInSource == true ? "resolved" : null), x.sig?.ActorKey?.Contains('@') == true ? x.sig.ActorKey : null));
            }
        }

        if (item.TriggerEventId is { } tid)
        {
            var trigger = await db.TriggerEvents.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tid, ct);
            var threads = await db.TriggerThreads.AsNoTracking().Where(t => t.TriggerEventId == tid && !hidden.Contains(t.ConnectionId)).ToListAsync(ct);
            var providers = await db.Connections.AsNoTracking().Where(c => threads.Select(t => t.ConnectionId).Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Provider, ct);
            foreach (var t in threads.Where(t => mine || t.UserId == null || t.UserId == item.OwnerId))
            {
                if (refs.Any(r => r.Source.ThreadId == t.ThreadId))
                {
                    continue;
                }

                // Another person's mailbox thread is read only by them: a manager gets the stored line.
                refs.Add(new Ref(new SourceRef(providers.GetValueOrDefault(t.ConnectionId, Providers.Gmail), trigger?.ExternalId ?? t.ThreadId, t.ThreadId, trigger?.Url,
                    t.Subject ?? trigger?.Summary, mine ? t.ConnectionId : null, trigger?.Summary, t.SenderName ?? t.SenderEmail, trigger?.OccurredAt,
                    State: t.RepliedAt is null ? null : "replied"), t.SenderEmail));
            }
        }

        if (item.ExternalItemId is { } x2 && await db.ExternalItems.AsNoTracking().SingleOrDefaultAsync(e => e.Id == x2, ct) is { } external
            && !refs.Any(r => r.Url == external.Url))
        {
            var connectionId = external.ConnectionId;
            if (external.Provider == Providers.Twenty)
            {
                connectionId ??= await db.Connections.AsNoTracking().Where(c => c.Provider == Providers.Twenty).OrderBy(c => c.IsSample).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            }
            else if (external.Provider == SignalProviders.GitHub && mine && connectionId is null && item.OwnerId is { } owner)
            {
                // A linked issue: read it with the owner's own GitHub.
                connectionId = await db.Connections.AsNoTracking().Where(c => c.Provider == SignalProviders.GitHub && c.UserId == owner).OrderBy(c => c.IsSample).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            }

            refs.Add(new Ref(new SourceRef(external.Provider, external.ExternalId, external.Provider == SignalProviders.GitHub ? null : external.ExternalId, external.Url,
                external.Title, mine ? connectionId : null, State: external.State), null));
        }

        return refs;
    }
}
