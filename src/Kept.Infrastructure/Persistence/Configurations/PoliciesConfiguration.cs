using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class ResponsePolicyConfiguration : IEntityTypeConfiguration<ResponsePolicy>
{
    public void Configure(EntityTypeBuilder<ResponsePolicy> policy)
    {
        policy.OrgTable("response_policies", t => t.HasCheckConstraint("ck_response_policies_window", "target_minutes > 0 AND deadline_minutes >= target_minutes"));
        policy.Property(p => p.Name).HasMaxLength(200);
        policy.Property(p => p.ClientTier).HasMaxLength(100);
        policy.Property(p => p.EligibleRole).HasMaxLength(100);
        policy.Property(p => p.WebhookSecretCiphertext).HasMaxLength(4000);
        policy.Property(p => p.Key).HasMaxLength(80);
        policy.Property(p => p.TemplateKey).HasMaxLength(80);
        policy.Property(p => p.SenderFilters).HasDefaultValueSql("'{}'");
        policy.HasIndex(p => new { p.OrgId, p.Name }).IsUnique();
        // Global: the webhook URL finds its org by the key alone.
        policy.HasIndex(p => p.Key).IsUnique();
        policy.User(p => p.LastAssignedUserId, DeleteBehavior.SetNull);
        policy.HasOne<Kept.Core.Integrations.Connection>().WithMany().HasForeignKey(p => p.SharedInboxConnectionId).OnDelete(DeleteBehavior.SetNull);
        policy.User(p => p.NamedUserId, DeleteBehavior.SetNull);
        policy.User(p => p.BackupUserId, DeleteBehavior.SetNull);
        policy.HasOne<Context>().WithMany().HasForeignKey(p => p.TaskContextId).OnDelete(DeleteBehavior.SetNull);
        policy.OwnsMany(p => p.Escalation, s => s.ToJson());
    }
}

internal sealed class TriggerEventConfiguration : IEntityTypeConfiguration<TriggerEvent>
{
    public void Configure(EntityTypeBuilder<TriggerEvent> e)
    {
        e.OrgTable("trigger_events");
        e.Property(x => x.ExternalId).HasMaxLength(500);
        e.Property(x => x.Summary).HasMaxLength(1000);
        e.Property(x => x.Url).HasMaxLength(2000);
        e.Property(x => x.ClientTier).HasMaxLength(100);
        e.HasIndex(x => new { x.OrgId, x.Source, x.ExternalId }).IsUnique();
        e.HasOne<ResponsePolicy>().WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ClientTierRuleConfiguration : IEntityTypeConfiguration<ClientTierRule>
{
    public void Configure(EntityTypeBuilder<ClientTierRule> rule)
    {
        rule.OrgTable("client_tier_rules");
        rule.Property(r => r.Pattern).HasMaxLength(320);
        rule.Property(r => r.Tier).HasMaxLength(100);
        rule.Property(r => r.CrmOverrideField).HasMaxLength(100);
        rule.HasIndex(r => new { r.OrgId, r.Pattern }).IsUnique();
    }
}
