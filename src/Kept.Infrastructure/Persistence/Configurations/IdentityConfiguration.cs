using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class OrganisationConfiguration : IEntityTypeConfiguration<Organisation>
{
    public void Configure(EntityTypeBuilder<Organisation> org)
    {
        org.ToTable("organisations");
        org.Property(o => o.Name).HasMaxLength(200);
        org.Property(o => o.TimeZone).HasMaxLength(64);
        org.Property(o => o.DefaultLanguage).HasMaxLength(8);
        org.Property(o => o.MonthlyAiBudget).HasPrecision(12, 2);
        org.OwnsMany(o => o.BusinessHours, h => h.ToJson());
    }
}

internal sealed class KeptUserConfiguration : IEntityTypeConfiguration<KeptUser>
{
    public void Configure(EntityTypeBuilder<KeptUser> user)
    {
        user.Property(u => u.DisplayName).HasMaxLength(200);
        user.Property(u => u.Language).HasMaxLength(8);
        user.Property(u => u.TimeZone).HasMaxLength(64);
        user.Property(u => u.JobRole).HasMaxLength(100);
        user.Property(u => u.Country).HasMaxLength(2);
        user.Property(u => u.SetupStep).HasMaxLength(32);
        user.Property(u => u.SetupTemplate).HasMaxLength(64);
        user.HasIndex(u => u.OrgId);
        user.HasOne<Organisation>().WithMany().HasForeignKey(u => u.OrgId).OnDelete(DeleteBehavior.Restrict);
        user.HasOne<KeptUser>().WithMany().HasForeignKey(u => u.BackupUserId).OnDelete(DeleteBehavior.SetNull);
        user.HasOne<Team>().WithMany().HasForeignKey(u => u.SetupTeamId).OnDelete(DeleteBehavior.SetNull);
    }
}
