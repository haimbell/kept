using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class AttentionDismissalConfiguration : IEntityTypeConfiguration<AttentionDismissal>
{
    public void Configure(EntityTypeBuilder<AttentionDismissal> d)
    {
        d.OrgTable("attention_dismissals", t => t.HasCheckConstraint("ck_attention_dismissals_target", "(work_item_id IS NULL) <> (plan_event_id IS NULL)"));
        d.HasIndex(x => new { x.UserId, x.WorkItemId }).IsUnique().HasFilter("work_item_id IS NOT NULL");
        d.HasIndex(x => new { x.UserId, x.PlanEventId }).IsUnique().HasFilter("plan_event_id IS NOT NULL");
        d.User(x => x.UserId);
        d.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        d.HasOne<PlanEvent>().WithMany().HasForeignKey(x => x.PlanEventId).OnDelete(DeleteBehavior.Cascade);
    }
}
