namespace Kept.Api.Sources.GitHub;

/// <summary>
/// The org's GitHub App, normally created in one click through GitHub's App Manifest flow and saved in Settings →
/// Connections. Every field can be overridden from the environment (GitHub__AppId, GitHub__ClientId,
/// GitHub__ClientSecret, GitHub__WebhookSecret, GitHub__PrivateKey, GitHub__Slug).
/// </summary>
public sealed class GitHubOptions
{
    public const string Section = "GitHub";

    public string? AppId { get; set; }
    public string? Slug { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>Verifies webhook deliveries (X-Hub-Signature-256). Without it the webhook endpoint refuses everything and polling alone runs.</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>The App's private key (PEM), which signs the App JWT used to list installations.</summary>
    public string? PrivateKey { get; set; }

    /// <summary>
    /// The address GitHub (and people's browsers) reach Kept at, e.g. https://kept.example.com. Default: what Kept sees
    /// on the request. Webhooks need it reachable from the internet; without that, polling alone runs.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>Override when the public URL differs from what the app sees; default {public url}/api/connections/github/callback.</summary>
    public string? RedirectUri { get; set; }

    /// <summary>At most this many result pages (50 each) per search and sync; the next sync resumes.</summary>
    public int MaxSearchPages { get; set; } = 4;

    /// <summary>Per-person OAuth needs the client id and secret.</summary>
    public bool Enabled => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    /// <summary>Listing installations needs the App id and private key.</summary>
    public bool CanSignJwt => !string.IsNullOrWhiteSpace(AppId) && !string.IsNullOrWhiteSpace(PrivateKey);

    /// <summary>"https://github.com/apps/{slug}/installations/new": pick more repositories (a private app installs only on its owner).</summary>
    public string? InstallUrl => string.IsNullOrWhiteSpace(Slug) ? null : $"https://github.com/apps/{Uri.EscapeDataString(Slug)}/installations/new";
}
