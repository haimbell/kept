using Kept.Core.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class SlackSettingsConfiguration : IEntityTypeConfiguration<SlackSettings>
{
    public void Configure(EntityTypeBuilder<SlackSettings> s)
    {
        s.OrgTable("slack_settings");
        s.HasKey(x => x.OrgId);
        // One row per org, keyed by the org itself: never a generated key.
        s.Property(x => x.OrgId).ValueGeneratedNever();
        s.Property(x => x.IgnoredChannels).HasDefaultValueSql("'{}'");
        s.User(x => x.UpdatedById, DeleteBehavior.SetNull);
    }
}
