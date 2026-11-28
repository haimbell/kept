using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>Links a Kept user to their account in GitHub, Jira, the CRM…</summary>
public sealed class ExternalIdentity : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public required string Provider { get; init; }
    public required string ExternalUserId { get; init; }
    public string? Login { get; set; }

    /// <summary>Proposed matches stay unconfirmed until the person or an admin accepts them.</summary>
    public bool Confirmed { get; set; }
}
