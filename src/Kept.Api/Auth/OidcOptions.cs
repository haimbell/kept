namespace Kept.Api.Auth;

/// <summary>One generic OpenID Connect provider (Google, Microsoft Entra, Keycloak, Authentik, …), set by config or env (Oidc__Authority, …).</summary>
public sealed class OidcOptions
{
    public const string Section = "Oidc";
    public const string Scheme = "oidc";

    public string? Authority { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>Shown on the sign-in button.</summary>
    public string DisplayName { get; set; } = "Single sign-on";

    /// <summary>Create a member account for unknown users with a verified email. Off: only existing users can sign in.</summary>
    public bool AutoProvision { get; set; }

    /// <summary>Limits auto-provisioning to these email domains (empty: any domain).</summary>
    public string[] AllowedDomains { get; set; } = [];

    /// <summary>
    /// Match accounts by email only when the provider says it is verified. Turn off only for a provider
    /// that never sends email_verified and whose emails users cannot change (else anyone could claim any email).
    /// </summary>
    public bool RequireVerifiedEmail { get; set; } = true;

    public bool RequireHttpsMetadata { get; set; } = true;

    public bool Enabled => !string.IsNullOrWhiteSpace(Authority) && !string.IsNullOrWhiteSpace(ClientId);
}
