using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>Which notifications a person wants pushed. No row means all on: enabling a device is the opt-in.</summary>
public sealed class NotificationSettings : IOrgScoped
{
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public bool ActNow { get; set; } = true;
    public bool NeedsYou { get; set; } = true;
    public bool Morning { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool Wants(NotificationType type) => type switch
    {
        NotificationType.ActNow => ActNow,
        NotificationType.NeedsYou => NeedsYou,
        NotificationType.Morning => Morning,
        _ => true,
    };
}
