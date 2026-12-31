using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal sealed class WorkItemConfiguration : IEntityTypeConfiguration<WorkItem>
{
    public void Configure(EntityTypeBuilder<WorkItem> item)
    {
        item.OrgTable("work_items", t =>
        {
            t.HasCheckConstraint("ck_work_items_rank", $"rank BETWEEN {WorkItem.MinRank} AND {WorkItem.MaxRank}");
            t.HasCheckConstraint("ck_work_items_min_block", "min_block_minutes BETWEEN 1 AND 1440");
        });
        item.Property(i => i.Title).HasMaxLength(300);
        item.Property(i => i.Notes).HasMaxLength(10_000);
        item.Property(i => i.SourceUrl).HasMaxLength(2000);
        item.HasIndex(i => new { i.OrgId, i.OwnerId, i.Status });
        item.HasIndex(i => i.GoalId);
        item.HasIndex(i => i.TriggerEventId);
        item.User(i => i.OwnerId, DeleteBehavior.SetNull);
        item.User(i => i.CreatedById, DeleteBehavior.Restrict);
        item.HasOne<Goal>().WithMany().HasForeignKey(i => i.GoalId).OnDelete(DeleteBehavior.SetNull);
        item.HasOne<Context>().WithMany().HasForeignKey(i => i.ContextId).OnDelete(DeleteBehavior.SetNull);
        item.HasOne<TriggerEvent>().WithMany().HasForeignKey(i => i.TriggerEventId).OnDelete(DeleteBehavior.SetNull);
        item.HasOne<ExternalItem>().WithMany().HasForeignKey(i => i.ExternalItemId).OnDelete(DeleteBehavior.SetNull);
        item.HasOne<RecurringWork>().WithMany().HasForeignKey(i => i.RecurringWorkId).OnDelete(DeleteBehavior.SetNull);
        item.HasOne<Routine>().WithMany().HasForeignKey(i => i.RoutineId).OnDelete(DeleteBehavior.SetNull);
        // One task per routine cycle: the job and an accept racing each other can't make a second.
        item.HasIndex(i => new { i.RoutineId, i.RoutineDue }).IsUnique().HasFilter("routine_id IS NOT NULL");
        item.Ignore(i => i.EffectiveEffortSeconds);
    }
}

internal sealed class PlanEventConfiguration : IEntityTypeConfiguration<PlanEvent>
{
    public void Configure(EntityTypeBuilder<PlanEvent> e)
    {
        e.OrgTable("plan_events");
        e.Property(x => x.Reason).HasMaxLength(1000);
        e.Property(x => x.ReasonCode).HasMaxLength(32);
        e.Property(x => x.Before).HasColumnType("jsonb");
        e.Property(x => x.After).HasColumnType("jsonb");
        e.HasIndex(x => new { x.WorkItemId, x.At });
        e.HasIndex(x => new { x.UserId, x.At });
        e.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<RecurringWork>().WithMany().HasForeignKey(x => x.RecurringWorkId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.CauseWorkItemId).OnDelete(DeleteBehavior.SetNull);
        e.User(x => x.ActorId, DeleteBehavior.SetNull);
        e.User(x => x.UserId, DeleteBehavior.Cascade);
    }
}

internal sealed class UndoableChangeConfiguration : IEntityTypeConfiguration<UndoableChange>
{
    public void Configure(EntityTypeBuilder<UndoableChange> c)
    {
        c.OrgTable("plan_changes");
        c.Property(x => x.State).HasColumnType("jsonb");
        c.HasIndex(x => new { x.UserId, x.At });
        c.HasIndex(x => new { x.ActorId, x.At });
        c.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        c.HasOne<RecurringWork>().WithMany().HasForeignKey(x => x.RecurringWorkId).OnDelete(DeleteBehavior.Cascade);
        c.User(x => x.UserId, DeleteBehavior.Cascade);
        c.User(x => x.ActorId, DeleteBehavior.Cascade);
    }
}

internal sealed class FrameMissConfiguration : IEntityTypeConfiguration<FrameMiss>
{
    public void Configure(EntityTypeBuilder<FrameMiss> m)
    {
        m.OrgTable("frame_misses");
        m.Property(x => x.Basis).HasMaxLength(FrameMiss.MaxBasisLength);
        // One open question per task, however often its week is replanned.
        m.HasIndex(x => x.WorkItemId).IsUnique().HasFilter("answered_at IS NULL");
        m.HasIndex(x => new { x.UserId, x.AnsweredAt });
        m.HasIndex(x => x.OwnerId);
        m.HasOne<WorkItem>().WithMany().HasForeignKey(x => x.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        m.User(x => x.UserId, DeleteBehavior.Cascade);
        m.User(x => x.OwnerId, DeleteBehavior.Cascade);
    }
}

internal sealed class GoalConfiguration : IEntityTypeConfiguration<Goal>
{
    public void Configure(EntityTypeBuilder<Goal> goal)
    {
        goal.OrgTable("goals", t => t.HasCheckConstraint("ck_goals_rank", "rank BETWEEN 0 AND 100"));
        goal.Property(g => g.Title).HasMaxLength(300);
        goal.Property(g => g.Notes).HasMaxLength(10_000);
        goal.HasIndex(g => new { g.OrgId, g.Status });
        goal.User(g => g.OwnerId, DeleteBehavior.Restrict);
        goal.User(g => g.AssigneeId, DeleteBehavior.SetNull);
        goal.HasOne<Goal>().WithMany().HasForeignKey(g => g.ParentGoalId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class ContextConfiguration : IEntityTypeConfiguration<Context>
{
    public void Configure(EntityTypeBuilder<Context> context)
    {
        context.OrgTable("contexts", t => t.HasCheckConstraint("ck_contexts_switch", "switch_cost_minutes BETWEEN 0 AND 120"));
        context.Property(c => c.Name).HasMaxLength(60);
        context.HasIndex(c => new { c.OrgId, c.Name }).IsUnique();
    }
}

internal sealed class UserContextSettingConfiguration : IEntityTypeConfiguration<UserContextSetting>
{
    public void Configure(EntityTypeBuilder<UserContextSetting> setting)
    {
        setting.OrgTable("user_context_settings", t => t.HasCheckConstraint("ck_user_context_settings_switch", "switch_cost_minutes BETWEEN 0 AND 120"));
        setting.HasIndex(s => new { s.UserId, s.ContextId }).IsUnique();
        setting.User(s => s.UserId);
        setting.HasOne<Context>().WithMany().HasForeignKey(s => s.ContextId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecurringWorkConfiguration : IEntityTypeConfiguration<RecurringWork>
{
    public void Configure(EntityTypeBuilder<RecurringWork> work)
    {
        work.OrgTable("recurring_work", t =>
        {
            t.HasCheckConstraint("ck_recurring_work_budget", "min_minutes >= 0 AND min_minutes <= target_minutes AND target_minutes <= max_minutes");
            t.HasCheckConstraint("ck_recurring_work_rank", "rank BETWEEN 0 AND 100");
        });
        work.Property(w => w.Title).HasMaxLength(300);
        work.Property(w => w.Note).HasMaxLength(500);
        work.Property(w => w.Link).HasMaxLength(2000);
        work.HasIndex(w => new { w.OrgId, w.OwnerId });
        work.User(w => w.OwnerId);
        work.HasOne<Context>().WithMany().HasForeignKey(w => w.ContextId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class RoutineConfiguration : IEntityTypeConfiguration<Routine>
{
    public void Configure(EntityTypeBuilder<Routine> routine)
    {
        routine.OrgTable("routines", t =>
        {
            t.HasCheckConstraint("ck_routines_due", "(cadence = 'Monthly' AND day_of_month BETWEEN 1 AND 31) OR (cadence = 'Weekly' AND weekday IS NOT NULL)");
            t.HasCheckConstraint("ck_routines_lead", $"lead_days BETWEEN 0 AND {Routine.MaxMonthlyLeadDays}");
            t.HasCheckConstraint("ck_routines_effort", $"effort_minutes BETWEEN 1 AND {WorkItem.MaxEffortSeconds / 60}");
        });
        routine.Property(r => r.Title).HasMaxLength(Routine.MaxTitleLength);
        routine.Property(r => r.Notes).HasMaxLength(Routine.MaxNotesLength);
        routine.HasIndex(r => new { r.OrgId, r.OwnerId });
        routine.HasIndex(r => new { r.OrgId, r.State });
        routine.Property(r => r.AcceptTokenHash).HasMaxLength(64);
        routine.HasIndex(r => r.AcceptTokenHash).IsUnique().HasFilter("accept_token_hash IS NOT NULL");
        routine.User(r => r.OwnerId);
        routine.User(r => r.CreatedById, DeleteBehavior.Restrict);
        routine.Ignore(r => r.FromSomeoneElse);
    }
}

internal sealed class CommitmentConfiguration : IEntityTypeConfiguration<Commitment>
{
    public void Configure(EntityTypeBuilder<Commitment> commitment)
    {
        commitment.OrgTable("commitments");
        // One open commitment per task; the closed ones are its history.
        commitment.HasIndex(c => c.WorkItemId).IsUnique().HasFilter("state = 'Open'");
        commitment.HasIndex(c => new { c.CommittedById, c.State });
        commitment.HasOne<WorkItem>().WithMany().HasForeignKey(c => c.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        commitment.User(c => c.CommittedById);
    }
}

internal sealed class ScheduledBlockConfiguration : IEntityTypeConfiguration<ScheduledBlock>
{
    public void Configure(EntityTypeBuilder<ScheduledBlock> block)
    {
        block.OrgTable("scheduled_blocks", t =>
        {
            t.HasCheckConstraint("ck_scheduled_blocks_target", "(work_item_id IS NULL) <> (recurring_work_id IS NULL)");
            t.HasCheckConstraint("ck_scheduled_blocks_times", "\"end\" > start");
        });
        block.HasIndex(b => new { b.UserId, b.Start });
        block.User(b => b.UserId);
        block.HasOne<WorkItem>().WithMany().HasForeignKey(b => b.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        block.HasOne<RecurringWork>().WithMany().HasForeignKey(b => b.RecurringWorkId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TimeEntryConfiguration : IEntityTypeConfiguration<TimeEntry>
{
    public void Configure(EntityTypeBuilder<TimeEntry> entry)
    {
        entry.OrgTable("time_entries", t => t.HasCheckConstraint("ck_time_entries_times", "\"end\" IS NULL OR \"end\" >= start"));
        entry.HasIndex(e => new { e.UserId, e.Start });
        entry.HasIndex(e => e.WorkItemId);
        entry.User(e => e.UserId);
        entry.HasOne<WorkItem>().WithMany().HasForeignKey(e => e.WorkItemId).OnDelete(DeleteBehavior.Cascade);
        entry.HasOne<RecurringWork>().WithMany().HasForeignKey(e => e.RecurringWorkId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PublicHolidayConfiguration : IEntityTypeConfiguration<PublicHoliday>
{
    public void Configure(EntityTypeBuilder<PublicHoliday> e)
    {
        e.OrgTable("public_holidays");
        e.Property(x => x.Country).HasMaxLength(2);
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.LocalName).HasMaxLength(200);
        e.HasIndex(x => new { x.OrgId, x.Country, x.Date }).IsUnique();
    }
}

internal sealed class CalendarEventConfiguration : IEntityTypeConfiguration<CalendarEvent>
{
    public void Configure(EntityTypeBuilder<CalendarEvent> e)
    {
        e.OrgTable("calendar_events", t => t.HasCheckConstraint("ck_calendar_events_times", "\"end\" > start"));
        e.Property(x => x.Title).HasMaxLength(500);
        e.Property(x => x.ExternalId).HasMaxLength(500);
        e.Property(x => x.Url).HasMaxLength(2000);
        e.HasIndex(x => new { x.UserId, x.Start });
        e.HasIndex(x => new { x.ConnectionId, x.ExternalId }).IsUnique().HasFilter("connection_id IS NOT NULL AND external_id IS NOT NULL");
        e.User(x => x.UserId);
        e.HasOne<Connection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
    }
}
