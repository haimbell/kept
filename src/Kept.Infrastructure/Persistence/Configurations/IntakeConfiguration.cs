using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class IncomingSignalConfiguration : IEntityTypeConfiguration<IncomingSignal>
{
    public void Configure(EntityTypeBuilder<IncomingSignal> s)
    {
        s.OrgTable("incoming_signals");
        s.Property(x => x.Provider).HasMaxLength(40);
        s.Property(x => x.ExternalId).HasMaxLength(300);
        s.Property(x => x.ThreadId).HasMaxLength(300);
        s.Property(x => x.Url).HasMaxLength(2000);
        s.Property(x => x.Title).HasMaxLength(IncomingSignal.MaxTitle);
        s.Property(x => x.ActionTitle).HasMaxLength(IncomingSignal.MaxTitle);
        s.Property(x => x.Snippet).HasMaxLength(IncomingSignal.MaxSnippet);
        s.Property(x => x.ActorName).HasMaxLength(200);
        s.Property(x => x.ActorKey).HasMaxLength(320);
        s.Property(x => x.Channel).HasMaxLength(200);
        s.Property(x => x.HintsJson).HasMaxLength(4000);
        s.Property(x => x.Reason).HasMaxLength(IncomingSignal.MaxReason);
        s.Property(x => x.Rule).HasMaxLength(80);
        s.Property(x => x.Context).HasMaxLength(100);
        s.Property(x => x.Model).HasMaxLength(120);
        s.Property(x => x.FeedbackNote).HasMaxLength(500);
        // One row per (provider, external id, person); team-wide signals (no person) are unique too.
        s.HasIndex(x => new { x.OrgId, x.Provider, x.ExternalId, x.UserId }).IsUnique().AreNullsDistinct(false);
        s.HasIndex(x => new { x.UserId, x.ReceivedAt });
        s.HasIndex(x => new { x.OrgId, x.ReceivedAt });
        s.HasIndex(x => x.WorkItemId);
        s.User(x => x.UserId);
        s.User(x => x.ResolvedByUserId, DeleteBehavior.SetNull);
        // Disconnecting a source removes what Kept read from it.
        s.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        s.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.SetNull);
        s.HasOne<TriggerEvent>().WithMany().HasForeignKey(x => x.TriggerEventId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class WorkItemSourceConfiguration : IEntityTypeConfiguration<WorkItemSource>
{
    public void Configure(EntityTypeBuilder<WorkItemSource> s)
    {
        s.OrgTable("work_item_sources");
        s.Property(x => x.Provider).HasMaxLength(40);
        s.Property(x => x.ExternalId).HasMaxLength(300);
        s.Property(x => x.ThreadId).HasMaxLength(300);
        s.Property(x => x.Url).HasMaxLength(2000);
        s.Property(x => x.Title).HasMaxLength(IncomingSignal.MaxTitle);
        s.HasIndex(x => new { x.WorkItemId, x.Provider, x.ExternalId }).IsUnique();
        s.HasIndex(x => new { x.OrgId, x.Provider, x.ThreadId });
        s.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        s.HasOne<IncomingSignal>().WithMany().HasForeignKey(x => x.SignalId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class IntakeRuleConfiguration : IEntityTypeConfiguration<IntakeRule>
{
    public void Configure(EntityTypeBuilder<IntakeRule> r)
    {
        r.OrgTable("intake_rules");
        r.Property(x => x.Provider).HasMaxLength(40);
        r.Property(x => x.Channel).HasMaxLength(200);
        r.Property(x => x.ActorKey).HasMaxLength(320);
        r.Property(x => x.Description).HasMaxLength(300);
        r.HasIndex(x => new { x.UserId, x.Provider });
        r.User(x => x.UserId);
        r.HasOne<IncomingSignal>().WithMany().HasForeignKey(x => x.FromSignalId).OnDelete(DeleteBehavior.SetNull);
    }
}
