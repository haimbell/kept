using Kept.Api.Sources;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Microsoft.Extensions.Options;

namespace Kept.Api.Intake;

/// <summary>
/// One sync of a signal connector (Slack, Confluence…): pull what changed since the cursor and hand each signal to the
/// sink. A person's connection only ever yields signals for that person; an org connection names its people itself.
/// Run by <c>SyncService</c> under the connection's lease, with the org set.
/// </summary>
public sealed class SignalSync(ISignalSink sink, TimeProvider clock, IOptions<SourcesOptions> options, ILogger<SignalSync> log)
{
    public async Task<int> SyncAsync(Connection connection, ISignalConnector connector, ConnectorSession session, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since = now.AddDays(-Math.Max(1, options.Value.MailLookbackDays));
        var signals = await connector.PullAsync(new SignalPull(session, connection.Id, connection.UserId, now, since), ct);
        var count = 0;
        foreach (var signal in signals)
        {
            // Consent: a person's connection speaks only for that person.
            var scoped = connection.Scope == ConnectionScope.User
                ? signal with { UserId = connection.UserId, ConnectionId = connection.Id, Provider = connection.Provider }
                : signal with { ConnectionId = connection.Id, Provider = connection.Provider };
            try
            {
                await sink.UpsertAsync(scoped, ct);
                count++;
            }
            catch (ArgumentException e)
            {
                // One malformed signal doesn't stop the rest of the sync.
                log.LogWarning(e, "Skipped a signal from {Provider}", connection.Provider);
            }
        }

        return count;
    }
}
