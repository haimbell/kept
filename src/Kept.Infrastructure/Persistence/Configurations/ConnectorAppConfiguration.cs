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
        s.User(x => x.UpdatedById, DeleteBehavior.SetNull);
    }
}
