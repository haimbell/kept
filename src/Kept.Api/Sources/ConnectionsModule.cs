using Kept.Api.Live;
using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Sync;
using Kept.Api.Sources.Twenty;
using Kept.Core.Integrations;
using Kept.Core.Policies;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources;

public sealed record ConnectionDto(
    Guid Id,
    string Provider,
    ConnectionScope Scope,
    string DisplayName,
    ConnectionStatus Status,
    DateTimeOffset ConnectedAt,
    DateTimeOffset? LastSyncedAt,
    string? LastError,
    TwentySettingsDto? Twenty,
    string? Label = null,
    bool Private = false,
    bool Sample = false,
    Fireflies.FirefliesStatusDto? Fireflies = null);

/// <summary>
/// A person's change to their own account: its label ("Work", "Personal", "Side project") and whether it is Private.
/// Applies to the account's Gmail and Calendar together. Omitted fields stay as they are.
/// </summary>
public sealed record ConnectionUpdate(string? Label = null, bool? Private = null);

/// <summary>Twenty's settings for the admin; the API key is never sent back.</summary>
/// <param name="BaseUrl">Where Kept calls Twenty's API.</param>
/// <param name="TierField">The field the admin chose; null when Kept detects it.</param>
/// <param name="DetectedTierField">What the last sync detected while <paramref name="TierField"/> is null; null when the CRM has no tier field.</param>
/// <param name="Tasks">Whether Twenty tasks become work in Kept, and what the last read found.</param>
/// <param name="LinkUrl">Where people open Twenty, when it differs from <paramref name="BaseUrl"/>; null when links follow it.</param>
/// <param name="IncludeAutoCreated">Records Twenty added from its email and calendar sync count as clients.</param>
/// <param name="Webhook">Whether Twenty tells Kept its changes as they happen (issue #163).</param>
public sealed record TwentySettingsDto(string BaseUrl, string? TierField, IReadOnlyDictionary<string, string>? TierMap, string? DetectedTierField, TwentyTasksDto Tasks, string? LinkUrl,
    bool IncludeAutoCreated = false, TwentyWebhookDto? Webhook = null);

/// <summary>Twenty's webhook to Kept. Url and Secret only while it isn't registered: the admin adds it in Twenty by hand.</summary>
/// <param name="LastEventAt">When Twenty last sent a change; null: never.</param>
/// <param name="Error">Why Kept couldn't register it.</param>
public sealed record TwentyWebhookDto(bool Registered, DateTimeOffset? LastEventAt, string? Error, string? Url, string? Secret);

/// <summary>Twenty tasks for the admin. The counts are null until tasks were read (or while tasks are off).</summary>
/// <param name="Open">Open tasks found in the workspace, assigned or not.</param>
/// <param name="Assigned">Of those, the ones assigned to people in Kept: each is that person's work.</param>
/// <param name="Error">Why the last tasks read failed; clients still synced.</param>
public sealed record TwentyTasksDto(bool Enabled, int? Open, int? Assigned, DateTimeOffset? ReadAt, string? Error);

public sealed record TwentyTasksInput(bool Enabled);

public sealed record WebhookDto(Guid PolicyId, string Name, string Path, PolicyStatus Status);

/// <summary>What a manager may know about a person's sources: whether they connected. Never what Kept read.</summary>
public sealed record PersonSourcesDto(Guid UserId, string Name, bool Calendar, bool Mailbox);

public sealed record ConnectionsDto(
    bool GoogleConfigured,
    bool MailboxPoliciesOn,
    bool CrmConnected,
    IReadOnlyList<ConnectionDto> Mine,
    IReadOnlyList<ConnectionDto> Org,
    IReadOnlyList<WebhookDto> Webhooks,
    IReadOnlyList<PersonSourcesDto> People);

/// <param name="Tasks">Tasks on or off; null keeps what was set (on for a new connection).</param>
/// <param name="LinkUrl">Optional: where people open Twenty, when Kept reaches it at another address. Empty: links follow <paramref name="BaseUrl"/>.</param>
/// <param name="IncludeAutoCreated">Records Twenty added from its email and calendar sync count as clients; null keeps what was set (off for a new connection).</param>
public sealed record TwentyInput(string? BaseUrl, string? ApiKey, string? TierField, Dictionary<string, string>? TierMap, bool? Tasks = null, string? LinkUrl = null,
    bool? IncludeAutoCreated = null);

/// <summary>
/// <c>/api/connections</c>: the person's own connections (calendar, mailbox), the org's (CRM, shared inbox,
/// webhooks; details for admins only), and for managers who has connected, nothing more.
/// </summary>
public sealed class ConnectionsModule : IEndpointModule
{
    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/connections").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, IOptions<GoogleOptions> google,
            IOptions<TwentyWebhookOptions> hooks, HttpContext http, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var all = await db.Connections.AsNoTracking().Where(c => c.Status != ConnectionStatus.Disconnected).OrderBy(c => c.ConnectedAt).ToListAsync(ct);
            var errors = await db.JobLeases.AsNoTracking().Where(j => j.ConnectionId != null).ToDictionaryAsync(j => j.ConnectionId!.Value, j => j.LastError, ct);

            ConnectionDto Dto(Connection c, bool details) => new(
                c.Id, c.Provider, c.Scope, c.DisplayName, c.Status, c.ConnectedAt, c.LastSyncedAt,
                details ? errors.GetValueOrDefault(c.Id) : null,
                details && c.Provider == Providers.Twenty && c.CredentialsCiphertext is { } cipher ? TwentyDto(protector.Unprotect(cipher), c.SyncCursor, c.Id, c.LastEventAt, hooks.Value.PublicBase(http)) : null,
                c.Label, c.Private, c.IsSample,
                details && c.Provider == Kept.Core.Intake.SignalProviders.Fireflies && c.CredentialsCiphertext is { } key ? Fireflies.FirefliesModule.Status(protector.Unprotect(key), c.SyncCursor) : null);

            var mine = all.Where(c => c.Scope == ConnectionScope.User && c.UserId == me.Id).Select(c => Dto(c, true)).ToList();
            var org = all.Where(c => c.Scope == ConnectionScope.Org).Select(c => Dto(c, me.IsAdmin)).ToList();

            var webhooks = me.IsAdmin
                ? await db.ResponsePolicies.AsNoTracking().Where(x => x.Source == TriggerSource.Webhook && x.Key != null)
                    .Select(x => new WebhookDto(x.Id, x.Name, "/api/hooks/signup/" + x.Key, x.Status)).ToListAsync(ct)
                : [];

            var people = new List<PersonSourcesDto>();
            if (me.IsManager)
            {
                var visible = me.IsAdmin
                    ? await db.Users.AsNoTracking().Where(u => u.OrgId == me.OrgId).Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct)
                    : await db.Users.AsNoTracking().Where(u => db.TeamMembers.Any(m => m.UserId == u.Id && db.Teams.Any(t => t.Id == m.TeamId && t.ManagerId == me.Id)))
                        .Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
                // A sample source isn't the person's real one.
                var personal = all.Where(c => c.Scope == ConnectionScope.User && !c.IsSample).ToList();
                people = [.. visible.OrderBy(u => u.DisplayName).Select(u => new PersonSourcesDto(u.Id, u.DisplayName,
                    personal.Any(c => c.UserId == u.Id && c.Provider == Providers.GoogleCalendar),
                    personal.Any(c => c.UserId == u.Id && c.Provider == Providers.Gmail)))];
            }

            var mailboxPolicies = await db.ResponsePolicies.AnyAsync(x => x.Source == TriggerSource.Mailbox && x.Status == PolicyStatus.On, ct);
            return Results.Ok(new ConnectionsDto(google.Value.Enabled, mailboxPolicies, all.Any(c => c.Provider == Providers.Twenty), mine, org, webhooks, people));
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector,
            IEnumerable<IConnectionRevoker> revokers, Kept.Api.Sample.SampleDataService samples, ILogger<ConnectionsModule> log, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var connection = await db.Connections.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (connection is null) return Results.NotFound();
            // A person disconnects their own; an admin the org's. Nobody removes someone else's personal connection.
            var allowed = connection.Scope == ConnectionScope.User ? connection.UserId == me.Id : me.IsAdmin;
            if (!allowed) return Results.Forbid();
            // A sample source goes with everything it made, as "Remove sample data" does.
            if (connection.IsSample)
            {
                await samples.RemoveAsync(me.Id, connection.Provider, me.IsAdmin, ct);
                return Results.NoContent();
            }

            // Revoke the grant at the provider first (Slack's auth.revoke), best effort: the connection goes either way.
            foreach (var revoker in revokers.Where(r => r.Provider == connection.Provider))
            {
                try
                {
                    if (connection.CredentialsCiphertext is { } cipher) await revoker.RevokeAsync(connection, protector.Unprotect(cipher), ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogWarning(e, "Revoking {Provider} for connection {Id} failed; disconnecting anyway", connection.Provider, connection.Id);
                }
            }

            // Cascades: cached calendar events, CRM records, thread links and the sync job go with it.
            db.Connections.Remove(connection);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // The owner names their account and marks it Private; the account's other connection (Gmail and Calendar) follows.
        group.MapPatch("/{id:guid}", async (Guid id, ConnectionUpdate input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ILiveNotifier live, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var connection = await db.Connections.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (connection is null) return Results.NotFound();
            if (connection.Scope != ConnectionScope.User || connection.UserId != me.Id) return Results.Forbid();
            if (!ConnectionPrivacy.IsGoogleAccount(connection))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["id"] = ["Only a Google account has a label and a Private switch."] });
            }

            if (input.Label is not null && AccountLabels.Clean(input.Label) is null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["label"] = ["Give the account a name, e.g. Work or Personal."] });
            }

            // The sample calendar and mailbox are one sample account, apart from any real one.
            var account = await db.Connections
                .Where(c => c.UserId == me.Id && c.IsSample == connection.IsSample && (connection.IsSample || c.DisplayName == connection.DisplayName)
                    && (c.Provider == Providers.Gmail || c.Provider == Providers.GoogleCalendar))
                .ToListAsync(ct);
            foreach (var c in account)
            {
                if (input.Label is not null) c.Label = AccountLabels.Clean(input.Label);
                if (input.Private is { } priv) c.Private = priv;
            }

            await db.SaveChangesAsync(ct);
            if (input.Private is { } isPrivate)
            {
                // Work already created from the account follows the switch.
                if (await ConnectionPrivacy.ApplyAsync(db, [.. account.Select(c => c.Id)], isPrivate, ct) > 0) live.Changed(connection.OrgId, LiveTopics.Plan);
            }

            return Results.Ok(new ConnectionDto(connection.Id, connection.Provider, connection.Scope, connection.DisplayName, connection.Status, connection.ConnectedAt,
                connection.LastSyncedAt, null, null, connection.Label, connection.Private, connection.IsSample));
        });

        group.MapPost("/{id:guid}/sync", async (Guid id, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, SyncService sync, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            var connection = await db.Connections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (connection is null) return Results.NotFound();
            var allowed = connection.Scope == ConnectionScope.User ? connection.UserId == me.Id : me.IsAdmin;
            if (!allowed) return Results.Forbid();
            var result = await sync.RunNowAsync(JobLease.SyncKey(id), ct);
            return result.Ran ? Results.Ok(new { error = result.Error }) : Results.Conflict(new { error = "busy" });
        });

        group.MapPut("/twenty", async (TwentyInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, TimeProvider clock,
            ITwentyClient twenty, IOptions<TwentyWebhookOptions> hooks, HttpContext http, ILogger<ConnectionsModule> log, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            // A sample CRM stays beside the real one until the admin removes it.
            var existing = await db.Connections.FirstOrDefaultAsync(c => c.Provider == Providers.Twenty && !c.IsSample, ct);
            var previous = existing?.CredentialsCiphertext is { } cipher ? TwentySettings.FromJson(protector.Unprotect(cipher)) : null;

            var errors = new Dictionary<string, string[]>();
            var baseUrl = input.BaseUrl?.Trim().TrimEnd('/') ?? "";
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) errors["baseUrl"] = ["Use the workspace's address, e.g. https://api.twenty.com."];
            // Optional: empty means links open at the API's address.
            var linkUrl = string.IsNullOrWhiteSpace(input.LinkUrl) ? null : input.LinkUrl.Trim().TrimEnd('/');
            if (linkUrl is not null && (!Uri.TryCreate(linkUrl, UriKind.Absolute, out var link) || link.Scheme is not ("https" or "http"))) errors["linkUrl"] = ["Use the address people open Twenty at, e.g. https://crm.example.com, or leave it empty."];
            var apiKey = string.IsNullOrWhiteSpace(input.ApiKey) ? previous?.ApiKey : input.ApiKey.Trim();
            if (string.IsNullOrEmpty(apiKey)) errors["apiKey"] = ["Paste an API key from Twenty's settings."];
            // Optional: empty means "detect it", and a CRM with no tier field is fine.
            var tierField = string.IsNullOrWhiteSpace(input.TierField) ? null : input.TierField.Trim();
            if (tierField?.Length > 100) errors["tierField"] = ["Use the field's API name, at most 100 characters, or leave it empty."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            // The same workspace keeps its webhook; another workspace (or key) registers its own.
            var sameWorkspace = previous is not null && previous.BaseUrl == baseUrl && previous.ApiKey == apiKey;
            var settings = new TwentySettings(baseUrl, apiKey!, tierField, input.TierMap is { Count: > 0 } map ? map : null, previous?.DetectedTierField,
                input.Tasks ?? previous?.TasksEnabled ?? true, linkUrl, input.IncludeAutoCreated ?? previous?.IncludeAutoCreated ?? false,
                previous?.WebhookSecret, sameWorkspace ? previous!.WebhookId : null);
            if (existing is null)
            {
                existing = new Connection { Provider = Providers.Twenty, Scope = ConnectionScope.Org, ConnectedById = me.Id, DisplayName = "Twenty CRM", ConnectedAt = clock.GetUtcNow() };
                db.Connections.Add(existing);
            }

            settings = await TwentyWebhooks.RegisterAsync(twenty, settings, existing.Id, hooks.Value.PublicBase(http), log, ct);

            existing.CredentialsCiphertext = protector.Protect(settings.ToJson());
            existing.Status = ConnectionStatus.Active;
            existing.SyncCursor = null;
            // The first sync runs on the runner's next pass; after that it repeats on its own.
            await Schedule(db, existing.Id, clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new ConnectionDto(existing.Id, existing.Provider, existing.Scope, existing.DisplayName, existing.Status, existing.ConnectedAt, existing.LastSyncedAt, null,
                TwentyDto(settings.ToJson(), null, existing.Id, null, hooks.Value.PublicBase(http))));
        });

        // Tasks on or off for the org, without touching the key or the tier field. Turning them on reads them at once.
        group.MapPut("/twenty/tasks", async (TwentyTasksInput input, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, ISecretProtector protector, TimeProvider clock, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            if (!me.IsAdmin) return Results.Forbid();
            // The real CRM's tasks: the sample CRM has none.
            var existing = await db.Connections.FirstOrDefaultAsync(c => c.Provider == Providers.Twenty && c.Status != ConnectionStatus.Disconnected && !c.IsSample, ct);
            if (existing?.CredentialsCiphertext is not { } cipher) return Results.NotFound();
            var settings = TwentySettings.FromJson(protector.Unprotect(cipher)) with { TasksEnabled = input.Enabled };
            existing.CredentialsCiphertext = protector.Protect(settings.ToJson());
            if (input.Enabled) await Schedule(db, existing.Id, clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new ConnectionDto(existing.Id, existing.Provider, existing.Scope, existing.DisplayName, existing.Status, existing.ConnectedAt, existing.LastSyncedAt, null,
                TwentyDto(settings.ToJson(), existing.SyncCursor, existing.Id, existing.LastEventAt, null)));
        });
    }

    /// <summary>Due now: the runner syncs a new connection on its next pass.</summary>
    public static async Task Schedule(KeptDbContext db, Guid connectionId, DateTimeOffset now, CancellationToken ct)
    {
        var key = JobLease.SyncKey(connectionId);
        var job = await db.JobLeases.SingleOrDefaultAsync(j => j.Key == key, ct);
        if (job is null)
        {
            db.JobLeases.Add(new JobLease { Key = key, ConnectionId = connectionId, NextRunAt = now });
        }
        else
        {
            job.NextRunAt = now;
            job.Failures = 0;
            job.LastError = null;
        }
    }

    private static TwentySettingsDto TwentyDto(string json, string? cursor, Guid connectionId, DateTimeOffset? lastEventAt, string? publicBase)
    {
        var s = TwentySettings.FromJson(json);
        var state = TwentySyncState.Parse(cursor);
        var tasks = s.TasksEnabled
            ? new TwentyTasksDto(true, state.OpenTasks, state.AssignedTasks, state.TasksAt, state.TasksError)
            : new TwentyTasksDto(false, null, null, null, null);
        // Registered: only whether and when. Not registered: what the admin pastes into Twenty's Webhooks settings.
        var webhook = new TwentyWebhookDto(s.WebhookId is not null, lastEventAt, s.WebhookError,
            s.WebhookId is null && publicBase is not null ? publicBase.TrimEnd('/') + TwentyWebhooks.Path(connectionId) : null,
            s.WebhookId is null ? s.WebhookSecret : null);
        return new TwentySettingsDto(s.BaseUrl, string.IsNullOrWhiteSpace(s.TierField) ? null : s.TierField, s.TierMap, string.IsNullOrWhiteSpace(s.TierField) ? s.DetectedTierField : null, tasks,
            string.IsNullOrWhiteSpace(s.LinkUrl) ? null : s.LinkUrl, s.IncludeAutoCreated, webhook);
    }
}
