using Kept.Api.Intake;
using Kept.Api.Notifications;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Policies;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.Sync;

public sealed record JobResult(bool Ran, string? Error);

/// <summary>
/// Runs background jobs under their lease: a connection's sync (credentials decrypted for the run only, the cursor
/// kept), an org's policy clock tick, its notify pass (Web Push) or its morning messages. Called by <see cref="SyncRunner"/> and by "sync now".
/// </summary>
public sealed class SyncService(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<SourcesOptions> options,
    IOptions<PushOptions> push,
    ILogger<SyncService> log)
{
    public static readonly string Owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    /// <summary>The sync error when the provider ended the grant: the connection shows "Reconnect".</summary>
    public const string ReconnectError = "reconnect";

    /// <summary>Runs every due job once. Returns how many ran.</summary>
    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<JobLeases>().EnsureOrgJobsAsync(clock.GetUtcNow(), ct);
        }

        var ran = 0;
        while (!ct.IsCancellationRequested && ran < 1000)
        {
            ClaimedJob? job;
            await using (var scope = scopes.CreateAsyncScope())
            {
                job = await scope.ServiceProvider.GetRequiredService<JobLeases>().ClaimAsync(Owner, clock.GetUtcNow(), Lease, ct);
            }

            if (job is null)
            {
                break;
            }

            await RunClaimedAsync(job, ct);
            ran++;
        }

        return ran;
    }

    /// <summary>Runs one job now, due or not. Not run when another replica holds its lease.</summary>
    public async Task<JobResult> RunNowAsync(string key, CancellationToken ct)
    {
        ClaimedJob? job;
        await using (var scope = scopes.CreateAsyncScope())
        {
            job = await scope.ServiceProvider.GetRequiredService<JobLeases>().ClaimAsync(Owner, clock.GetUtcNow(), Lease, ct, key);
        }

        return job is null ? new JobResult(false, null) : new JobResult(true, await RunClaimedAsync(job, ct));
    }

    private TimeSpan Lease => TimeSpan.FromMinutes(options.Value.LeaseMinutes);

    private async Task<string?> RunClaimedAsync(ClaimedJob job, CancellationToken ct)
    {
        string? error = null;
        string? provider = null;
        var policyJob = job.Key.StartsWith("policies:", StringComparison.Ordinal);
        var notifyJob = job.Key.StartsWith("notify:", StringComparison.Ordinal);
        var morningJob = job.Key.StartsWith("morning:", StringComparison.Ordinal);
        await using (var scope = scopes.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            using var _ = sp.GetRequiredService<ICurrentOrg>().Use(job.OrgId);
            try
            {
                if (policyJob)
                {
                    await sp.GetRequiredService<EscalationService>().TickAsync(ct);
                }
                else if (notifyJob)
                {
                    await sp.GetRequiredService<NotificationService>().TickAsync(ct);
                }
                else if (morningJob)
                {
                    await sp.GetRequiredService<MorningService>().TickAsync(ct);
                }
                else if (job.ConnectionId is { } id)
                {
                    provider = await SyncConnectionAsync(sp, id, ct);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var auth = e is GoogleAuthException or Kept.Core.Intake.ConnectorAuthException;
                // "reconnect": Google ended the grant (invalid_grant), so only signing in to that account again helps.
                error = e is GoogleAuthException { GrantEnded: true } ? ReconnectError : auth ? "auth" : e.GetType().Name;
                log.LogWarning(e, "Job {Key} failed", job.Key);
                if (job.ConnectionId is { } failed)
                {
                    await MarkAsync(sp, failed, auth ? ConnectionStatus.NeedsAttention : null, ct);
                }
            }
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            var leases = scope.ServiceProvider.GetRequiredService<JobLeases>();
            var now = clock.GetUtcNow();
            var failures = error is null ? 0 : await leases.FailuresAsync(job.Key, ct) + 1;
            var next = error is not null
                ? now.AddMinutes(Math.Min(60, Math.Pow(2, failures)))
                : policyJob ? now.AddSeconds(options.Value.PolicyTickSeconds)
                : notifyJob ? now.AddSeconds(Math.Max(1, push.Value.TickSeconds))
                : morningJob ? now.AddSeconds(60)
                : provider == Providers.Twenty ? now.AddMinutes(options.Value.CrmSyncIntervalMinutes)
                : now.AddMinutes(options.Value.SyncIntervalMinutes);
            await leases.CompleteAsync(job.Key, Owner, now, next, error, ct);
        }

        return error;
    }

    /// <summary>Syncs the connection; returns its provider, or null when there was nothing to sync.</summary>
    private static async Task<string?> SyncConnectionAsync(IServiceProvider sp, Guid connectionId, CancellationToken ct)
    {
        var db = sp.GetRequiredService<KeptDbContext>();
        var protector = sp.GetRequiredService<ISecretProtector>();
        var connection = await db.Connections.SingleOrDefaultAsync(c => c.Id == connectionId, ct);
        if (connection is null || connection.Status == ConnectionStatus.Disconnected || connection.CredentialsCiphertext is null)
        {
            return null;
        }

        var session = new ConnectorSession(protector.Unprotect(connection.CredentialsCiphertext), connection.SyncCursor);
        switch (connection.Provider)
        {
            case Providers.GoogleCalendar:
                await sp.GetRequiredService<CalendarSync>().SyncAsync(connection, sp.GetRequiredService<GoogleCalendarConnector>(), session, ct);
                break;
            case Providers.Gmail or Providers.SharedGmail:
                var mailbox = GoogleCredentials.FromJson(session.Credentials).Email;
                await sp.GetRequiredService<MailboxSync>().SyncAsync(connection, sp.GetRequiredService<GmailConnector>(), session, mailbox, ct);
                break;
            case Providers.Twenty:
                await sp.GetRequiredService<CrmSync>().SyncAsync(connection, sp.GetRequiredService<Twenty.TwentyConnector>(), session, ct);
                break;
            default:
                // Any other provider: a signal connector (Slack, Confluence…) registered as ISignalConnector.
                var connector = sp.GetServices<Kept.Core.Intake.ISignalConnector>().FirstOrDefault(c => c.Provider == connection.Provider);
                if (connector is null)
                {
                    return null;
                }

                await sp.GetRequiredService<SignalSync>().SyncAsync(connection, connector, session, ct);
                break;
        }

        if (session.CredentialsChanged)
        {
            connection.CredentialsCiphertext = protector.Protect(session.Credentials);
        }

        connection.SyncCursor = session.Cursor;
        connection.LastSyncedAt = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        connection.Status = ConnectionStatus.Active;
        await db.SaveChangesAsync(ct);
        return connection.Provider;
    }

    private static async Task MarkAsync(IServiceProvider sp, Guid connectionId, ConnectionStatus? status, CancellationToken ct)
    {
        if (status is null)
        {
            return;
        }

        // A fresh context: the failed one may hold half-applied changes.
        await using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        using var _ = scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(sp.GetRequiredService<ICurrentOrg>().OrgId!.Value);
        await db.Connections.Where(c => c.Id == connectionId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, status.Value), ct);
    }
}

/// <summary>The hosted loop: every few seconds, run what is due. Each replica runs one; leases keep them apart.</summary>
public sealed class SyncRunner(SyncService sync, IOptions<SourcesOptions> options, ILogger<SyncRunner> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RunnerEnabled)
        {
            return;
        }

        // Let migrations and startup finish first.
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await sync.RunDueAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Sync runner pass failed");
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, options.Value.PollSeconds)), stoppingToken);
        }
    }
}
