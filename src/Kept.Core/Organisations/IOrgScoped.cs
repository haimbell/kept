namespace Kept.Core.Organisations;

/// <summary>
/// A row that belongs to one organisation. Every such entity gets the org query filter in the DbContext,
/// so a query only ever sees the signed-in user's organisation.
/// </summary>
public interface IOrgScoped
{
    Guid OrgId { get; }
}
