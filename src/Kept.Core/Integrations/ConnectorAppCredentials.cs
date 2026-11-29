using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// An OAuth app registration an admin saved in Settings → Connections (Slack app, Google Cloud OAuth client,
/// Atlassian app), one row per org and app key. The secrets are encrypted with Data Protection and never leave the
/// server. A value set in the environment (Slack__ClientId…) always wins over the one stored here.
/// </summary>
public sealed class ConnectorAppCredentials : IOrgScoped
{
    public const int MaxLength = 512;

    public Guid OrgId { get; init; }

    /// <summary>slack, google or atlassian.</summary>
    public required string Key { get; init; }

    public string? ClientId { get; set; }
    public string? ClientSecretCiphertext { get; set; }

    /// <summary>Slack only: verifies Events API requests.</summary>
    public string? SigningSecretCiphertext { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedById { get; set; }
}
