using Kept.Core.Integrations;

namespace Kept.Core.Intake;

/// <summary>
/// A connector that reports signals (Slack, Confluence, GitHub, Jira…). The leased sync runner calls
/// <see cref="PullAsync"/> for each active connection whose <see cref="Connection.Provider"/> equals
/// <see cref="IConnector.Provider"/>, with the decrypted credentials and the stored cursor, then hands every signal to
/// the <see cref="ISignalSink"/> and saves the cursor and any refreshed credentials. Read-only: never write back.
/// Register it as <c>services.AddScoped&lt;ISignalConnector, MyConnector&gt;()</c> in an <c>IServiceModule</c>.
/// </summary>
public interface ISignalConnector : IConnector
{
    /// <summary>
    /// What changed since the cursor. Set <c>pull.Session.Cursor</c> to where the next pull starts, and call
    /// <c>pull.Session.UpdateCredentials</c> after refreshing a token. Throw <see cref="ConnectorAuthException"/>
    /// when the person must reconnect (the connection is marked "needs attention").
    /// </summary>
    Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct);
}

/// <param name="UserId">The connection's owner (signals for them carry this user), or null for an org connection.</param>
/// <param name="Since">The cursor's absence means the first pull: look back no further than this.</param>
public sealed record SignalPull(ConnectorSession Session, Guid ConnectionId, Guid? UserId, DateTimeOffset Now, DateTimeOffset Since);

/// <summary>The source's credentials no longer work (revoked, expired refresh token): the person must reconnect.</summary>
public class ConnectorAuthException(string message) : Exception(message);

/// <summary>
/// A source Kept can connect, for the Sources status and the Connections screen. Register one per provider:
/// <c>services.AddSingleton(new SourceDescriptor("slack", "Slack", ConnectionScope.User))</c>.
/// </summary>
/// <param name="Scope">User: each person connects their own. Org: an admin connects it once.</param>
/// <param name="NeedsConsent">Reading it needs the person's explicit consent (a mailbox, chat messages).</param>
public sealed record SourceDescriptor(string Provider, string Name, ConnectionScope Scope, bool NeedsConsent = false);
