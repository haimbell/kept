using Kept.Core.Integrations;

namespace Kept.Api.Sources;

/// <summary>
/// Called when a person (or an admin, for the org's) disconnects a source, before the connection and what Kept read
/// from it are deleted: revoke the grant at the provider. Best effort; the connection goes either way. Register one
/// per provider as <c>services.AddScoped&lt;IConnectionRevoker, MyRevoker&gt;()</c>.
/// </summary>
public interface IConnectionRevoker
{
    string Provider { get; }

    /// <param name="credentials">The connection's decrypted credentials.</param>
    Task RevokeAsync(Connection connection, string credentials, CancellationToken ct);
}
