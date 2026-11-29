using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class TeamConfiguration : IEntityTypeConfiguration<Team>
{
    public void Configure(EntityTypeBuilder<Team> team)
    {
        team.OrgTable("teams");
        team.Property(t => t.Name).HasMaxLength(200);
        team.HasIndex(t => new { t.OrgId, t.Name }).IsUnique();
        team.User(t => t.ManagerId, DeleteBehavior.SetNull);
        team.HasMany(t => t.Members).WithOne().HasForeignKey(m => m.TeamId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TeamMemberConfiguration : IEntityTypeConfiguration<TeamMember>
{
    public void Configure(EntityTypeBuilder<TeamMember> member)
    {
        member.OrgTable("team_members");
        member.HasKey(m => new { m.TeamId, m.UserId });
        member.HasIndex(m => m.UserId);
        member.User(m => m.UserId);
    }
}

internal sealed class WorkingHoursConfiguration : IEntityTypeConfiguration<WorkingHours>
{
    public void Configure(EntityTypeBuilder<WorkingHours> hours)
    {
        hours.OrgTable("working_hours");
        hours.HasIndex(h => h.UserId).IsUnique();
        hours.User(h => h.UserId);
        hours.OwnsMany(h => h.Periods, p => p.ToJson());
    }
}

/// <summary>No timestamp columns on purpose: nobody may learn when a constant was set or changed.</summary>
internal sealed class ConstantConfiguration : IEntityTypeConfiguration<Constant>
{
    public void Configure(EntityTypeBuilder<Constant> constant)
    {
        constant.OrgTable("constants", t =>
        {
            t.HasCheckConstraint("ck_constants_owner_or_team", "(owner_id IS NULL) <> (team_id IS NULL)");
            t.HasCheckConstraint("ck_constants_duration", $"duration_minutes BETWEEN 1 AND {Constant.MaxDurationMinutes}");
            t.HasCheckConstraint("ck_constants_window", "(window_start IS NULL) = (window_end IS NULL) AND (window_start IS NULL OR window_end > window_start)");
        });
        constant.Property(c => c.Name).HasMaxLength(100);
        constant.Property(c => c.Note).HasMaxLength(500);
        constant.Property(c => c.Link).HasMaxLength(2000);
        constant.Property(c => c.Days).HasColumnType("integer[]");
        constant.OwnsMany(c => c.Overrides, o => o.ToJson());
        constant.HasIndex(c => c.OwnerId);
        constant.HasIndex(c => c.TeamId);
        constant.User(c => c.OwnerId);
        constant.HasOne<Team>().WithMany().HasForeignKey(c => c.TeamId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LoadTargetConfiguration : IEntityTypeConfiguration<LoadTarget>
{
    public void Configure(EntityTypeBuilder<LoadTarget> target)
    {
        target.OrgTable("load_targets", t =>
        {
            t.HasCheckConstraint("ck_load_targets_range", "min_percent >= 0 AND max_percent <= 150 AND min_percent <= max_percent");
            t.HasCheckConstraint("ck_load_targets_scope",
                "(scope = 'Organisation' AND team_id IS NULL AND role IS NULL AND user_id IS NULL)"
                + " OR (scope = 'Team' AND team_id IS NOT NULL)"
                + " OR (scope = 'Role' AND role IS NOT NULL)"
                + " OR (scope = 'Person' AND user_id IS NOT NULL)");
        });
        target.Property(t => t.Role).HasMaxLength(100);
        target.Property(t => t.Note).HasMaxLength(300);
        target.HasIndex(t => new { t.OrgId, t.Scope });
        target.HasOne<Team>().WithMany().HasForeignKey(t => t.TeamId).OnDelete(DeleteBehavior.Cascade);
        target.User(t => t.UserId);
    }
}
