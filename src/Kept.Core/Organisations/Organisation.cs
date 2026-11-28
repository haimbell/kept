namespace Kept.Core.Organisations;

/// <summary>
/// The tenant. v1 runs one organisation per install; a solo user is an organisation of one.
/// </summary>
public sealed class Organisation
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public OrgMode Mode { get; set; }
    public required string TimeZone { get; set; }
    public required string DefaultLanguage { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public enum OrgMode
{
    Organisation = 0,
    Solo = 1,
}
