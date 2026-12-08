using Kept.Core.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class AgentSessionConfiguration : IEntityTypeConfiguration<AgentSession>
{
    public void Configure(EntityTypeBuilder<AgentSession> s)
    {
        s.OrgTable("agent_sessions");
        s.Property(x => x.Repo).HasMaxLength(AgentSession.MaxRepoLength);
        s.Property(x => x.Branch).HasMaxLength(AgentSession.MaxBranchLength);
        s.Property(x => x.Thread).HasMaxLength(AgentSession.MaxRepoLength + 20);
        s.Property(x => x.Client).HasMaxLength(AgentSession.MaxClientLength);
        s.Property(x => x.Summary).HasMaxLength(AgentSession.MaxSummaryLength);
        s.Property(x => x.PullRequestUrl).HasMaxLength(AgentSession.MaxUrlLength);
        s.OwnsMany(x => x.Spans, span => span.ToJson());
        // One open session per person, repo and branch: a heartbeat finds it, and starting again continues it.
        s.HasIndex(x => new { x.UserId, x.Repo, x.Branch }).IsUnique().HasFilter("finished_at IS NULL");
        s.HasIndex(x => x.WorkItemId);
        s.User(x => x.UserId);
        s.HasOne<Kept.Core.Planning.WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
    }
}
