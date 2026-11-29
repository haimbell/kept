using Kept.Core.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class ConnectorAppCredentialsConfiguration : IEntityTypeConfiguration<ConnectorAppCredentials>
{
    public void Configure(EntityTypeBuilder<ConnectorAppCredentials> s)
    {
        s.OrgTable("connector_apps");
        s.HasKey(x => new { x.OrgId, x.Key });
        s.Property(x => x.OrgId).ValueGeneratedNever();
        s.Property(x => x.Key).HasMaxLength(32);
        s.Property(x => x.ClientId).HasMaxLength(ConnectorAppCredentials.MaxLength);
        s.Property(x => x.AppId).HasMaxLength(32);
        s.Property(x => x.Slug).HasMaxLength(100);
        s.Property(x => x.PublicUrl).HasMaxLength(300);
        s.User(x => x.UpdatedById, DeleteBehavior.SetNull);
    }
}

internal sealed class GitHubInstallationConfiguration : IEntityTypeConfiguration<GitHubInstallation>
{
    public void Configure(EntityTypeBuilder<GitHubInstallation> s)
    {
        s.OrgTable("github_installations");
        s.HasKey(x => x.InstallationId);
        s.Property(x => x.InstallationId).ValueGeneratedNever();
        s.Property(x => x.AccountLogin).HasMaxLength(100);
        s.Property(x => x.AccountType).HasMaxLength(20);
        s.Property(x => x.RepositorySelection).HasMaxLength(20);
        s.Property(x => x.Repositories).HasDefaultValueSql("'{}'");
        s.HasIndex(x => x.OrgId);
    }
}
