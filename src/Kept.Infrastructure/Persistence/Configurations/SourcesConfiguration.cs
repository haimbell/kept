using Kept.Core.Alerts;
using Kept.Core.Integrations;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class JobLeaseConfiguration : IEntityTypeConfiguration<JobLease>
{
    public void Configure(EntityTypeBuilder<JobLease> j)
    {
        j.OrgTable("job_leases");
        j.HasKey(x => x.Key);
        j.Property(x => x.Key).HasMaxLength(120);
        j.Property(x => x.LeaseOwner).HasMaxLength(120);
        j.Property(x => x.LastError).HasMaxLength(2000);
        j.HasIndex(x => x.NextRunAt);
        j.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CrmRecordConfiguration : IEntityTypeConfiguration<CrmRecord>
{
    public void Configure(EntityTypeBuilder<CrmRecord> r)
    {
        r.OrgTable("crm_records");
        r.Property(x => x.ExternalId).HasMaxLength(200);
        r.Property(x => x.Name).HasMaxLength(300);
        r.Property(x => x.Domain).HasMaxLength(255);
        r.Property(x => x.CompanyExternalId).HasMaxLength(200);
        r.Property(x => x.Tier).HasMaxLength(100);
        r.HasIndex(x => new { x.ConnectionId, x.Kind, x.ExternalId }).IsUnique();
        r.HasIndex(x => new { x.OrgId, x.Domain });
        r.HasIndex(x => x.Emails).HasMethod("gin");
        r.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        r.User(x => x.OwnerUserId, DeleteBehavior.SetNull);
    }
}

internal sealed class TriggerThreadConfiguration : IEntityTypeConfiguration<TriggerThread>
{
    public void Configure(EntityTypeBuilder<TriggerThread> t)
    {
        t.OrgTable("trigger_threads");
        t.Property(x => x.ThreadId).HasMaxLength(200);
        t.Property(x => x.SenderEmail).HasMaxLength(320);
        t.Property(x => x.SenderName).HasMaxLength(200);
        t.Property(x => x.Subject).HasMaxLength(500);
        t.HasIndex(x => new { x.ConnectionId, x.ThreadId, x.TriggerEventId }).IsUnique();
        t.HasIndex(x => x.TriggerEventId);
        t.HasOne<TriggerEvent>().WithMany().HasForeignKey(x => x.TriggerEventId).OnDelete(DeleteBehavior.Cascade);
        t.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        t.User(x => x.UserId);
        t.User(x => x.RepliedByUserId, DeleteBehavior.SetNull);
    }
}

internal sealed class AlertConfiguration : IEntityTypeConfiguration<Alert>
{
    public void Configure(EntityTypeBuilder<Alert> a)
    {
        a.OrgTable("alerts");
        a.Property(x => x.Step).HasMaxLength(60);
        a.Property(x => x.Text).HasMaxLength(500);
        a.HasIndex(x => new { x.UserId, x.CreatedAt });
        a.HasIndex(x => new { x.UserId, x.WorkItemId, x.Kind, x.Step }).IsUnique().AreNullsDistinct(false);
        a.User(x => x.UserId);
        a.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        a.HasOne<TriggerEvent>().WithMany().HasForeignKey(x => x.TriggerEventId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class SkippedSourceItemConfiguration : IEntityTypeConfiguration<Kept.Core.Intake.SkippedSourceItem>
{
    public void Configure(EntityTypeBuilder<Kept.Core.Intake.SkippedSourceItem> r)
    {
        r.OrgTable("skipped_source_items");
        r.Property(x => x.Provider).HasMaxLength(60);
        r.Property(x => x.ExternalId).HasMaxLength(200);
        r.Property(x => x.Title).HasMaxLength(500);
        r.Property(x => x.Channel).HasMaxLength(300);
        r.Property(x => x.GroupId).HasMaxLength(200);
        r.Property(x => x.Url).HasMaxLength(2000);
        r.Property(x => x.For).HasMaxLength(200);
        r.Property(x => x.Reason).HasMaxLength(300);
        r.HasIndex(x => new { x.ConnectionId, x.OccurredAt });
        r.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
    }
}
