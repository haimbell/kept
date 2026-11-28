using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// A company or person read from the CRM (Twenty now, HubSpot later): who is a client, their tier and their account
/// owner. A CRM tier overrides the domain rules. Refreshed by each sync; Kept never writes back.
/// </summary>
public sealed class CrmRecord : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid ConnectionId { get; init; }
    public CrmRecordKind Kind { get; init; }
    public required string ExternalId { get; init; }
    public required string Name { get; set; }

    /// <summary>Companies: "brightpath.com". Lowercase.</summary>
    public string? Domain { get; set; }

    /// <summary>People: every address they use. Lowercase.</summary>
    public List<string> Emails { get; set; } = [];

    /// <summary>People: their company's external id.</summary>
    public string? CompanyExternalId { get; set; }

    /// <summary>The tier from the CRM's configured field, mapped to a Kept tier name. Null: the CRM has none.</summary>
    public string? Tier { get; set; }

    /// <summary>The account owner, matched to a Kept user by email.</summary>
    public Guid? OwnerUserId { get; set; }

    public DateTimeOffset SyncedAt { get; set; }
}

public enum CrmRecordKind
{
    Company = 0,
    Person = 1,
}
