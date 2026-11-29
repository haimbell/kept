using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// An OAuth app registration an admin saved in Settings → Connections (Slack app, Google Cloud OAuth client,
/// Atlassian app, GitHub App), one row per org and app key. The secrets are encrypted with Data Protection and never leave the
/// server. A value set in the environment (Slack__ClientId…) always wins over the one stored here.
/// </summary>
public sealed class ConnectorAppCredentials : IOrgScoped
{
    public const int MaxLength = 512;

    public Guid OrgId { get; init; }

    /// <summary>slack, google, atlassian or github.</summary>
    public required string Key { get; init; }

    public string? ClientId { get; set; }
    public string? ClientSecretCiphertext { get; set; }

    /// <summary>Slack: verifies Events API requests. GitHub: the webhook secret (X-Hub-Signature-256).</summary>
    public string? SigningSecretCiphertext { get; set; }

    /// <summary>GitHub only: the App's numeric id (the JWT issuer and the X-GitHub-Hook-Installation-Target-ID of its webhooks).</summary>
    public string? AppId { get; set; }

    /// <summary>GitHub only: the App's slug, for https://github.com/apps/{slug}/installations/new.</summary>
    public string? Slug { get; set; }

    /// <summary>GitHub only: the App's private key (PEM), which signs the App JWT.</summary>
    public string? PrivateKeyCiphertext { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedById { get; set; }
}
