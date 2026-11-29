using Kept.Api.Planning;
using Kept.Core.Alerts;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Policies;

/// <summary>
/// The policy clock tick for the current org (run by the job runner every minute): target passed, the policy's
/// escalation steps, a target at risk (hand it to the backup owner, else tell the manager), a mission nobody
/// claimed by half its window, and a missed deadline. Each alert fires once.
/// </summary>
public sealed class EscalationService(KeptDbContext db, PolicyPeople people, TriggerService triggers, TimeProvider clock)
{
    public async Task TickAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var open = await (
                from w in db.WorkItems
                join t in db.TriggerEvents on w.TriggerEventId equals t.Id
                join p in db.ResponsePolicies on t.PolicyId equals p.Id
                where w.Status == WorkStatus.Open && t.ResolvedAt == null
                select new { Item = w, Trigger = t, Policy = p })
            .ToListAsync(ct);

        foreach (var x in open)
        {
            await CheckAsync(x.Item, x.Trigger, x.Policy, now, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task CheckAsync(WorkItem item, TriggerEvent trigger, ResponsePolicy policy, DateTimeOffset now, CancellationToken ct)
    {
        var ownerId = item.OwnerId;
        // A private task (from the owner's personal account) is theirs alone: its clock tells only them.
        var managers = item.Private ? []
            : await people.ManagersOfAsync(ownerId is { } o ? [o] : (await people.EligibleAsync(policy, ct)).Select(u => u.Id), ct);
        var spec = await people.ClockAsync(policy, ownerId, ct);
        var percent = policy.DeadlineMinutes == 0 ? 100 : spec.Between(trigger.OccurredAt, now) * 100 / policy.DeadlineMinutes;
        var title = item.Title;

        async Task Tell(IEnumerable<Guid> who, AlertKind kind, AlertLevel level, string step)
        {
            foreach (var userId in who.Distinct())
            {
                await people.AlertAsync(userId, kind, level, item.Id, trigger.Id, title, step, dueAt: item.DeadlineAt, ct: ct);
            }
        }

        IEnumerable<Guid> Owner() => ownerId is { } id ? [id] : [];

        if (item.DeadlineAt is { } deadline && now >= deadline)
        {
            if (!await db.PlanEvents.AnyAsync(e => e.WorkItemId == item.Id && e.Kind == PlanEventKind.Missed, ct))
            {
                db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, UserId = ownerId, Kind = PlanEventKind.Missed, Reason = "Response deadline passed", At = now });
            }

            await Tell(Owner().Concat(managers), AlertKind.Missed, AlertLevel.Today, "deadline");
            return;
        }

        if (item.TargetAt is { } target && now >= target)
        {
            await Tell(ownerId is null ? managers : Owner(), AlertKind.TargetPassed, AlertLevel.ActNow, "target");
        }

        foreach (var step in policy.Escalation.Where(s => s.AtPercent is > 0 and < 100 && percent >= s.AtPercent))
        {
            var who = step.Notify switch
            {
                EscalationAudience.Owner => ownerId is null ? managers : Owner(),
                EscalationAudience.Manager => managers,
                _ => Owner().Concat(managers),
            };
            await Tell(who, AlertKind.Escalated, AlertLevel.ActNow, $"p{step.AtPercent}");
        }

        if (ownerId is null)
        {
            // Nobody claimed it by half the window: suggest the least loaded eligible person to the manager.
            if (percent >= 50)
            {
                await Tell(managers, AlertKind.MissionUnclaimed, AlertLevel.ActNow, "half");
            }

            return;
        }

        if (!item.Private && item.TargetAt is { } t && now < t && await AtRiskAsync(item, t, now, ct))
        {
            await EscalateAsync(item, trigger, policy, ownerId.Value, managers, now, ct);
        }
    }

    /// <summary>At risk: the plan has no block for it before its target, while effort is left.</summary>
    private async Task<bool> AtRiskAsync(WorkItem item, DateTimeOffset target, DateTimeOffset now, CancellationToken ct)
    {
        var blocks = await db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == item.Id && b.UserId == item.OwnerId).ToListAsync(ct);
        var future = blocks.Where(b => b.End > now).ToList();
        if (blocks.Count > 0 && future.Count == 0)
        {
            // Its planned time has passed: it counts as worked until the reply shows up.
            return false;
        }

        return future.Count == 0 || future.Max(b => b.End) > target;
    }

    /// <summary>Hand it to the backup owner when they have room before the target; otherwise the manager is told.</summary>
    private async Task EscalateAsync(WorkItem item, TriggerEvent trigger, ResponsePolicy policy, Guid ownerId, List<Guid> managers, DateTimeOffset now, CancellationToken ct)
    {
        var handed = await db.PlanEvents.AnyAsync(e => e.WorkItemId == item.Id && e.Kind == PlanEventKind.Escalated, ct);
        var backupId = policy.BackupUserId ?? await db.Users.Where(u => u.Id == ownerId).Select(u => u.BackupUserId).SingleOrDefaultAsync(ct);
        if (!handed && backupId is { } backup && backup != ownerId)
        {
            var check = await triggers.CapacityAsync(policy, backup, trigger.OccurredAt, ct);
            if (check.CanTakeInTime && !check.Away)
            {
                var tracked = await db.WorkItems.SingleAsync(w => w.Id == item.Id, ct);
                tracked.OwnerId = backup;
                tracked.UpdatedAt = now;
                db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, UserId = backup, ActorId = null, Kind = PlanEventKind.Escalated, Reason = "Target at risk: handed to the backup owner", At = now });
                await people.AlertAsync(ownerId, AlertKind.Escalated, AlertLevel.Today, item.Id, trigger.Id, item.Title, "backup", dueAt: item.TargetAt, ct: ct);
                await db.SaveChangesAsync(ct);
                await triggers.ReplanAsync(ownerId, item.Id, ct);
                var slot = await triggers.ReplanAsync(backup, item.Id, ct);
                await people.AlertAsync(backup, AlertKind.PolicyTask, AlertLevel.ActNow, item.Id, trigger.Id, item.Title, "backup", slot?.Start, slot?.End, item.TargetAt, ct);
                return;
            }
        }

        foreach (var manager in managers)
        {
            await people.AlertAsync(manager, AlertKind.DeadlineAtRisk, AlertLevel.ActNow, item.Id, trigger.Id, item.Title, "risk", dueAt: item.TargetAt, ct: ct);
        }
    }
}
