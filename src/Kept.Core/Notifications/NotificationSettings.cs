using Kept.Core.Organisations;

namespace Kept.Core.Notifications;

/// <summary>
/// Which notifications a person wants and where they go. No row means all on, by push: enabling a device is the
/// opt-in. Slack means a direct message from the org's Kept bot, when the admin added one and the person connected Slack.
/// </summary>
public sealed class NotificationSettings : IOrgScoped
{
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public bool ActNow { get; set; } = true;
    public bool NeedsYou { get; set; } = true;
    public bool Morning { get; set; } = true;
    public bool CheckIns { get; set; } = true;
    public NotificationChannel Channel { get; set; } = NotificationChannel.Push;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool Wants(NotificationType type) => type switch
    {
        NotificationType.ActNow => ActNow,
        NotificationType.NeedsYou => NeedsYou,
        NotificationType.Morning => Morning,
        NotificationType.CheckIn => CheckIns,
        _ => true,
    };

    public bool ByPush => Channel is NotificationChannel.Push or NotificationChannel.Both;

    public bool BySlack => Channel is NotificationChannel.Slack or NotificationChannel.Both;
}

/// <summary>Where a person's notifications go.</summary>
public enum NotificationChannel
{
    Push = 0,

    /// <summary>A Slack DM from the Kept bot.</summary>
    Slack = 1,

    Both = 2,
}
