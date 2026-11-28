using Kept.Core.Organisations;
using Kept.Core.Planning;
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
    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<PlanEvent> PlanEvents => Set<PlanEvent>();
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

        builder.Entity<WorkItem>(item =>
        {
            item.ToTable("work_items", t => t.HasCheckConstraint("ck_work_items_priority", "priority BETWEEN 1 AND 10"));
            item.Property(i => i.Title).HasMaxLength(300);
            item.Property(i => i.Notes).HasMaxLength(10_000);
            item.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
            item.Property(i => i.SourceUrl).HasMaxLength(2000);
            item.HasIndex(i => new { i.OrgId, i.OwnerId, i.Status });
            item.HasOne<Organisation>().WithMany().HasForeignKey(i => i.OrgId).OnDelete(DeleteBehavior.Restrict);
            item.HasOne<KeptUser>().WithMany().HasForeignKey(i => i.OwnerId).OnDelete(DeleteBehavior.SetNull);
            item.HasOne<KeptUser>().WithMany().HasForeignKey(i => i.CreatedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<PlanEvent>(e =>
        {
            e.ToTable("plan_events");
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.HasIndex(x => new { x.WorkItemId, x.At });
            e.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<KeptUser>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
