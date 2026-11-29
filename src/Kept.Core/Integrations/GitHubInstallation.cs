using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// Where the org's GitHub App is installed: one row per installation (a GitHub organisation or user account) and the
/// repositories it covers. Kept learns them from the installation webhooks and from listing the App's installations
/// with its JWT. Only names: no code, no repository content.
/// </summary>
public sealed class GitHubInstallation : IOrgScoped
{
    public const int MaxRepositories = 2000;

    public Guid OrgId { get; init; }

    /// <summary>GitHub's installation id, unique across GitHub.</summary>
    public long InstallationId { get; init; }

    /// <summary>The account it is installed on: "halden" (an organisation) or a user login.</summary>
    public required string AccountLogin { get; set; }

    /// <summary>"Organization" or "User".</summary>
    public string AccountType { get; set; } = "Organization";

    /// <summary>"all" (every repository of the account, now and later) or "selected".</summary>
    public string RepositorySelection { get; set; } = "selected";

    /// <summary>"owner/repo" names, lower case. For "all" this is what GitHub listed last time.</summary>
    public List<string> Repositories { get; set; } = [];

    /// <summary>An owner of the account suspended the App there: no events arrive and nothing can be read.</summary>
    public bool Suspended { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
