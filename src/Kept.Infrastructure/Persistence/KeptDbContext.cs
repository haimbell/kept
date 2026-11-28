using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kept.Infrastructure.Persistence;

public sealed class KeptDbContext(DbContextOptions<KeptDbContext> options)
    : IdentityDbContext<KeptUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Organisation>(org =>
        {
            org.ToTable("organisations");
            org.Property(o => o.Name).HasMaxLength(200);
            org.Property(o => o.Mode).HasConversion<string>().HasMaxLength(20);
            org.Property(o => o.TimeZone).HasMaxLength(64);
            org.Property(o => o.DefaultLanguage).HasMaxLength(8);
        });

        builder.Entity<KeptUser>(user =>
        {
            user.Property(u => u.DisplayName).HasMaxLength(200);
            user.Property(u => u.Language).HasMaxLength(8);
            user.Property(u => u.TimeZone).HasMaxLength(64);
            user.HasIndex(u => u.OrgId);
            user.HasOne<Organisation>().WithMany().HasForeignKey(u => u.OrgId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
