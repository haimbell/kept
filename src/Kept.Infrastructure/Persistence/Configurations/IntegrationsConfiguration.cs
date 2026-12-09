using Kept.Core.Access;
using Kept.Core.Ai;
using Kept.Core.Integrations;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class ConnectionConfiguration : IEntityTypeConfiguration<Connection>
{
    public void Configure(EntityTypeBuilder<Connection> c)
    {
        c.OrgTable("connections", t => t.HasCheckConstraint("ck_connections_scope", "(scope = 'User') = (user_id IS NOT NULL)"));
        c.Property(x => x.Provider).HasMaxLength(60);
        c.Property(x => x.DisplayName).HasMaxLength(200);
        c.Property(x => x.Label).HasMaxLength(Kept.Core.Integrations.AccountLabels.MaxLength);
        c.Property(x => x.CredentialsCiphertext).HasMaxLength(20_000);
        c.Property(x => x.SyncCursor).HasMaxLength(4000);
        c.Property(x => x.PendingReads).HasMaxLength(Connection.PendingReadsMaxLength);
        c.HasIndex(x => new { x.OrgId, x.Provider, x.UserId });
        c.User(x => x.UserId);
        c.User(x => x.ConnectedById, DeleteBehavior.Restrict);
    }
}

internal sealed class ExternalIdentityConfiguration : IEntityTypeConfiguration<ExternalIdentity>
{
    public void Configure(EntityTypeBuilder<ExternalIdentity> e)
    {
        e.OrgTable("external_identities");
        e.Property(x => x.Provider).HasMaxLength(60);
        e.Property(x => x.ExternalUserId).HasMaxLength(200);
        e.Property(x => x.Login).HasMaxLength(200);
        e.HasIndex(x => new { x.OrgId, x.Provider, x.ExternalUserId }).IsUnique();
        e.HasIndex(x => x.UserId);
        e.User(x => x.UserId);
    }
}

internal sealed class ExternalItemConfiguration : IEntityTypeConfiguration<ExternalItem>
{
    public void Configure(EntityTypeBuilder<ExternalItem> e)
    {
        e.OrgTable("external_items");
        e.Property(x => x.Provider).HasMaxLength(60);
        e.Property(x => x.ExternalId).HasMaxLength(200);
        e.Property(x => x.Url).HasMaxLength(2000);
        e.Property(x => x.Title).HasMaxLength(500);
        e.Property(x => x.State).HasMaxLength(100);
        e.HasIndex(x => new { x.OrgId, x.Provider, x.ExternalId }).IsUnique();
        e.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class McpClientConfiguration : IEntityTypeConfiguration<McpClient>
{
    public void Configure(EntityTypeBuilder<McpClient> c)
    {
        c.OrgTable("mcp_clients");
        c.Property(x => x.ClientId).HasMaxLength(200);
        c.Property(x => x.Name).HasMaxLength(200);
        c.HasIndex(x => x.ClientId).IsUnique();
        c.Property(x => x.RefreshTokenHash).HasMaxLength(64).IsFixedLength();
        c.HasIndex(x => x.RefreshTokenHash).IsUnique();
        c.User(x => x.UserId);
    }
}

internal sealed class PersonalAccessTokenConfiguration : IEntityTypeConfiguration<PersonalAccessToken>
{
    public void Configure(EntityTypeBuilder<PersonalAccessToken> t)
    {
        t.OrgTable("personal_access_tokens");
        t.Property(x => x.Name).HasMaxLength(200);
        t.Property(x => x.TokenHash).HasMaxLength(64).IsFixedLength();
        t.Property(x => x.Prefix).HasMaxLength(16);
        t.HasIndex(x => x.TokenHash).IsUnique();
        t.HasIndex(x => x.UserId);
        t.User(x => x.UserId);
    }
}

internal sealed class AiProviderConfiguration : IEntityTypeConfiguration<AiProvider>
{
    public void Configure(EntityTypeBuilder<AiProvider> p)
    {
        p.OrgTable("ai_providers");
        p.Property(x => x.Name).HasMaxLength(200);
        p.Property(x => x.Endpoint).HasMaxLength(2000);
        p.Property(x => x.ApiKeyCiphertext).HasMaxLength(4000);
        p.OwnsMany(x => x.Prices, price =>
        {
            price.ToJson();
            price.Property(x => x.Model).HasMaxLength(200);
        });
    }
}

internal sealed class AiUsageConfiguration : IEntityTypeConfiguration<AiUsage>
{
    public void Configure(EntityTypeBuilder<AiUsage> u)
    {
        u.OrgTable("ai_usage");
        u.Property(x => x.Model).HasMaxLength(200);
        u.Property(x => x.Feature).HasMaxLength(60);
        u.Property(x => x.Cost).HasPrecision(14, 6);
        u.HasIndex(x => new { x.OrgId, x.At });
        u.HasIndex(x => new { x.UserId, x.At });
        u.HasOne<AiProvider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.SetNull);
        u.User(x => x.UserId, Microsoft.EntityFrameworkCore.DeleteBehavior.SetNull);
        u.HasOne<Goal>().WithMany().HasForeignKey(x => x.GoalId).OnDelete(DeleteBehavior.SetNull);
        u.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.SetNull);
    }
}
