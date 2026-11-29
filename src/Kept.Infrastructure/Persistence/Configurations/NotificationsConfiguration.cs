using Kept.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class PushDeviceConfiguration : IEntityTypeConfiguration<PushDevice>
{
    public void Configure(EntityTypeBuilder<PushDevice> d)
    {
        d.OrgTable("push_devices");
        d.Property(x => x.Endpoint).HasMaxLength(PushDevice.MaxEndpointLength);
        d.Property(x => x.P256dh).HasMaxLength(200);
        d.Property(x => x.Auth).HasMaxLength(100);
        d.Property(x => x.Label).HasMaxLength(PushDevice.MaxLabelLength);
        // One browser, one row: subscribing again (or as someone else) replaces it.
        d.HasIndex(x => x.Endpoint).IsUnique();
        d.HasIndex(x => x.UserId);
        d.User(x => x.UserId);
    }
}

internal sealed class NotificationSettingsConfiguration : IEntityTypeConfiguration<NotificationSettings>
{
    public void Configure(EntityTypeBuilder<NotificationSettings> s)
    {
        s.OrgTable("notification_settings");
        s.HasKey(x => x.UserId);
        s.User(x => x.UserId);
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> n)
    {
        n.OrgTable("notifications");
        n.Property(x => x.Key).HasMaxLength(Notification.MaxKeyLength);
        n.Property(x => x.Title).HasMaxLength(Notification.MaxTitleLength);
        n.Property(x => x.Body).HasMaxLength(Notification.MaxBodyLength);
        n.Property(x => x.Url).HasMaxLength(Notification.MaxUrlLength);
        n.HasIndex(x => new { x.UserId, x.Key }).IsUnique();
        n.HasIndex(x => x.CreatedAt).HasFilter("sent_at IS NULL");
        n.User(x => x.UserId);
    }
}

internal sealed class VapidKeysConfiguration : IEntityTypeConfiguration<VapidKeys>
{
    public void Configure(EntityTypeBuilder<VapidKeys> v)
    {
        v.ToTable("vapid_keys", t => t.HasCheckConstraint("ck_vapid_keys_singleton", $"id = {VapidKeys.SingletonId}"));
        v.Property(x => x.Id).ValueGeneratedNever();
        v.Property(x => x.PublicKey).HasMaxLength(100);
    }
}

internal sealed class PlanSnapshotConfiguration : IEntityTypeConfiguration<PlanSnapshot>
{
    public void Configure(EntityTypeBuilder<PlanSnapshot> s)
    {
        s.OrgTable("plan_snapshots");
        s.HasKey(x => x.UserId);
        s.User(x => x.UserId);
        s.OwnsMany(x => x.Entries, e => e.ToJson());
    }
}

internal sealed class MorningMessageConfiguration : IEntityTypeConfiguration<MorningMessage>
{
    public void Configure(EntityTypeBuilder<MorningMessage> m)
    {
        m.OrgTable("morning_messages");
        m.Property(x => x.Text).HasMaxLength(MorningMessage.MaxTextLength);
        // One per person per local day: the morning job may run again (another replica, a retry) and finds it there.
        m.HasIndex(x => new { x.UserId, x.Date }).IsUnique();
        m.User(x => x.UserId);
    }
}
