using Kept.Api.Planning;
using Kept.Core.Alerts;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Policies;

/// <summary>Something outside happened that may start a response clock.</summary>
public sealed record TriggerInput
{
    public required TriggerSource Source { get; init; }

    /// <summary>Unique per trigger: the client message's Message-ID (the same in every mailbox), or the signup's id.</summary>
    public required string ExternalId { get; init; }

    /// <summary>When it really happened; the clock starts here, so a thread already waiting arrives with its age.</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    public required string Title { get; init; }

    /// <summary>The effort intake estimated; null uses the policy's task effort.</summary>
    public int? EffortSeconds { get; init; }
    public required string Summary { get; init; }
    public string? Url { get; init; }
    public string? SenderEmail { get; init; }

    /// <summary>Who it was sent to: the mailbox owner ("else the recipient"), the person DMed or mentioned in Slack.</summary>
    public Guid? RecipientUserId { get; init; }

    /// <summary>The webhook's policy; mail triggers find theirs by sender and tier.</summary>
    public ResponsePolicy? Policy { get; init; }

    /// <summary>An owner the event itself names (the webhook's ownerEmail): tried first.</summary>
    public Guid? NamedOwnerId { get; init; }

    public string? Tag { get; init; }
    public MailThreadLink? Thread { get; init; }

    /// <summary>
    /// Seen through the recipient's Private account (a personal mailbox): the task is theirs, whatever the policy's
    /// assignment, and private; its escalations tell nobody else.
    /// </summary>
    public bool Private { get; init; }
}

public sealed record MailThreadLink(Guid ConnectionId, Guid? UserId, string ThreadId, string SenderEmail, string? SenderName, string? Subject, DateTimeOffset LastInboundAt);

public sealed record TriggerOutcome(TriggerEvent Trigger, WorkItem? Task, bool Created, AssignmentReason? Reason);

/// <summary>
/// Turns a trigger into a deadline-bound task: picks the policy, assigns it (capacity first), sets the target and
/// deadline on working time, then replans the owner's remaining day and alerts them with the slot. When nobody
/// can take it in time it is an unassigned mission and every eligible member and the manager are alerted.
/// </summary>
public sealed class TriggerService(KeptDbContext db, PlanningService planning, ClientResolver clients, PolicyPeople people, TimeProvider clock, ILogger<TriggerService> log)
{
    /// <summary>Raises a trigger. Returns null when no policy is on for it (the event is ignored and nothing is stored).</summary>
    /// <param name="replan">Off only for seeding, which runs inside its own transaction.</param>
    public async Task<TriggerOutcome?> RaiseAsync(TriggerInput input, bool replan = true, CancellationToken ct = default)
    {
        var mail = input.Source is TriggerSource.Mailbox or TriggerSource.SharedInbox;
        // A thread in a shared inbox and in someone's own mailbox as a Cc is one trigger, not two.
        var existing = await db.TriggerEvents.FirstOrDefaultAsync(t => t.ExternalId == input.ExternalId
            && (mail ? t.Source == TriggerSource.Mailbox || t.Source == TriggerSource.SharedInbox : t.Source == input.Source), ct);
        if (existing is not null)
        {
            await LinkThreadAsync(existing, input.Thread, ct);
            await db.SaveChangesAsync(ct);
            var task = await db.WorkItems.FirstOrDefaultAsync(w => w.TriggerEventId == existing.Id, ct);
            return new TriggerOutcome(existing, task, false, null);
        }

        await clients.LoadAsync(ct);
        var match = input.SenderEmail is { } sender ? clients.Resolve(sender) : null;
        var policy = input.Policy;
        if (policy is null && input.SenderEmail is not null && match is not null && !match.Internal)
        {
            var policies = await db.ResponsePolicies.AsNoTracking().Where(p => p.Status == PolicyStatus.On).ToListAsync(ct);
            policy = PolicyMatch.ForSender(policies, input.SenderEmail, match.Tier, match.IsClient,
                input.Source == TriggerSource.SharedInbox ? input.Thread?.ConnectionId : null);
        }

        if (policy is null)
        {
            return null;
        }

        policy = await db.ResponsePolicies.SingleAsync(p => p.Id == policy.Id, ct);
        var now = clock.GetUtcNow();
        var (decision, preferred) = input.Private && input.RecipientUserId is { } recipient
            ? (new AssignmentDecision(recipient, AssignmentReason.Strategy), new List<Guid> { recipient })
            : await AssignAsync(policy, input, match, ct);
        var ownerId = decision.OwnerId;

        var spec = await people.ClockAsync(policy, ownerId, ct);
        var target = spec.Add(input.OccurredAt, policy.TargetMinutes);
        var deadline = spec.Add(input.OccurredAt, policy.DeadlineMinutes);

        var trigger = new TriggerEvent
        {
            PolicyId = policy.Id,
            Source = input.Source,
            ExternalId = input.ExternalId,
            OccurredAt = input.OccurredAt,
            DetectedAt = now,
            Summary = Trim(input.Summary, 1000),
            Url = input.Url,
            ClientTier = match?.Tier,
        };
        db.TriggerEvents.Add(trigger);
        await LinkThreadAsync(trigger, input.Thread, ct);

        var creator = ownerId ?? (preferred.Count > 0 ? preferred[0] : (await people.ManagersOfAsync([], ct)).FirstOrDefault());
        var item = new WorkItem
        {
            OwnerId = ownerId,
            CreatedById = creator,
            Title = Trim(input.Title, 300),
            TimeClass = TimeClass.DeadlineBound,
            Horizon = Horizon.Today,
            Rank = 80,
            HintEffortSeconds = input.EffortSeconds ?? policy.TaskEffortSeconds ?? 20 * 60,
            MinBlockMinutes = policy.TaskMinBlockMinutes,
            ContextId = policy.TaskContextId,
            TargetAt = target,
            DeadlineAt = deadline,
            TriggerEventId = trigger.Id,
            Tags = input.Tag is null ? [] : [input.Tag],
            SourceUrl = input.Url,
            Private = input.Private,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.WorkItems.Add(item);
        db.PlanEvents.Add(new PlanEvent { WorkItemId = item.Id, UserId = ownerId, Kind = PlanEventKind.Created, Reason = $"Response policy: {policy.Name}", At = now });
        if (ownerId is not null)
        {
            policy.LastAssignedUserId = ownerId;
        }

        if (ownerId is null)
        {
            var eligible = (await people.EligibleAsync(policy, ct)).Select(u => u.Id).ToList();
            foreach (var userId in eligible.Concat(await people.ManagersOfAsync(eligible, ct)).Distinct())
            {
                await people.AlertAsync(userId, AlertKind.UnassignedMission, AlertLevel.ActNow, item.Id, trigger.Id, item.Title, dueAt: target, ct: ct);
            }
        }

        await db.SaveChangesAsync(ct);

        if (ownerId is { } owner)
        {
            var slot = replan ? await ReplanAsync(owner, item.Id, ct) : null;
            // Short targets interrupt; the rest is bundled into today's alerts.
            var level = policy.TargetMinutes <= 60 ? AlertLevel.ActNow : AlertLevel.Today;
            await people.AlertAsync(owner, AlertKind.PolicyTask, level, item.Id, trigger.Id, item.Title, slotStart: slot?.Start, slotEnd: slot?.End, dueAt: target, ct: ct);
            await db.SaveChangesAsync(ct);
        }

        return new TriggerOutcome(trigger, item, true, decision.Reason);
    }

    /// <summary>Interrupt replan of the owner's remaining day; if the task's slot is not today, the week.</summary>
    public async Task<Interval?> ReplanAsync(Guid ownerId, Guid taskId, CancellationToken ct)
    {
        try
        {
            var today = await TodayOfAsync(ownerId, ct);
            var outcome = await planning.PlanAsync(ownerId, today, ReplanMode.Interrupt, ct);
            var first = outcome.Plan.Blocks.Where(b => b.TaskId == taskId).OrderBy(b => b.Start).FirstOrDefault();
            if (first is null)
            {
                outcome = await planning.PlanAsync(ownerId, today, ReplanMode.Week, ct);
                first = outcome.Plan.Blocks.Where(b => b.TaskId == taskId).OrderBy(b => b.Start).FirstOrDefault();
            }

            return first?.At;
        }
        catch (InvalidOperationException e)
        {
            // Planning failures never lose the trigger: the task exists and the next plan picks it up.
            log.LogWarning(e, "Replan after a trigger failed for {UserId}", ownerId);
            return null;
        }
    }

    private async Task<(AssignmentDecision Decision, List<Guid> Preferred)> AssignAsync(ResponsePolicy policy, TriggerInput input, ClientMatch? match, CancellationToken ct)
    {
        var strategy = policy.Assignment;
        var preferred = new List<Guid>();
        if (input.NamedOwnerId is { } named)
        {
            preferred.Add(named);
            if (strategy is not AssignmentStrategy.Unassigned)
            {
                strategy = AssignmentStrategy.NamedPerson;
            }
        }

        if (policy.Assignment == AssignmentStrategy.NamedPerson && policy.NamedUserId is { } n) preferred.Add(n);
        if (policy.Assignment == AssignmentStrategy.CrmOwner)
        {
            if (match?.CrmOwnerId is { } crmOwner) preferred.Add(crmOwner);
            if (input.RecipientUserId is { } recipient) preferred.Add(recipient);
        }

        if (policy.Assignment == AssignmentStrategy.Recipient && input.RecipientUserId is { } addressee) preferred.Add(addressee);

        preferred = [.. preferred.Distinct()];
        if (strategy == AssignmentStrategy.Unassigned)
        {
            return (Assignment.Decide(strategy, [], [], null, null), preferred);
        }

        var pool = strategy is AssignmentStrategy.RoundRobin or AssignmentStrategy.LeastLoaded or AssignmentStrategy.ByRole
            ? (await people.EligibleAsync(policy, ct)).Select(u => u.Id).ToList()
            : [];
        // CRM owner or recipient with nobody to name (a shared inbox, a webhook): fall to the eligible pool, least loaded.
        if (strategy is (AssignmentStrategy.CrmOwner or AssignmentStrategy.NamedPerson or AssignmentStrategy.Recipient) && preferred.Count == 0)
        {
            pool = (await people.EligibleAsync(policy, ct)).Select(u => u.Id).ToList();
            strategy = AssignmentStrategy.LeastLoaded;
        }

        Guid? backupId = policy.BackupUserId;
        if (backupId is null && preferred.Count > 0)
        {
            backupId = await db.Users.Where(u => u.Id == preferred[0]).Select(u => u.BackupUserId).SingleOrDefaultAsync(ct);
        }

        var checks = new Dictionary<Guid, AssignmentCandidate>();
        async Task<AssignmentCandidate> Check(Guid userId)
        {
            if (!checks.TryGetValue(userId, out var c))
            {
                c = await CapacityAsync(policy, userId, input.OccurredAt, ct);
                checks[userId] = c;
            }

            return c;
        }

        var preferredChecks = new List<AssignmentCandidate>();
        foreach (var id in preferred) preferredChecks.Add(await Check(id));
        var poolChecks = new List<AssignmentCandidate>();
        foreach (var id in pool) poolChecks.Add(await Check(id));
        var backup = backupId is { } b ? await Check(b) : null;

        return (Assignment.Decide(strategy, preferredChecks, poolChecks, backup, policy.LastAssignedUserId), preferred);
    }

    /// <summary>The capacity check: can this person place the task before its target on their own working time?</summary>
    public async Task<AssignmentCandidate> CapacityAsync(ResponsePolicy policy, Guid userId, DateTimeOffset occurredAt, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var spec = await people.ClockAsync(policy, userId, ct);
        var target = spec.Add(occurredAt, policy.TargetMinutes);
        var deadline = spec.Add(occurredAt, policy.DeadlineMinutes);
        var away = await people.AwayAsync(userId, now, ct);
        var candidate = new SchedTask
        {
            Id = Guid.NewGuid(),
            TimeClass = TimeClass.DeadlineBound,
            RemainingMinutes = Math.Max(1, (int)Math.Ceiling((policy.TaskEffortSeconds ?? 1200) / 60.0)),
            MinBlockMinutes = policy.TaskMinBlockMinutes,
            ContextId = policy.TaskContextId,
            Horizon = Horizon.Today,
            Rank = 80,
            TargetAt = target,
            DeadlineAt = deadline,
            CreatedAt = now,
        };

        var today = await TodayOfAsync(userId, ct);
        var (inputs, fit) = await planning.FitAsync(userId, today, candidate, ct);
        var load = inputs.Blocks.Sum(x => (int)(x.End - x.Start).TotalMinutes);
        // A target in next week's working time: check that week too.
        if (!fit.Fits && target >= inputs.Days[^1].End)
        {
            var targetDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(target, inputs.Zone).DateTime);
            (_, fit) = await planning.FitAsync(userId, targetDay, candidate, ct);
        }

        return new AssignmentCandidate(userId, fit.Fits, away, load, fit.Placement.Count > 0 ? fit.Placement.Max(p => p.End) : null);
    }

    private async Task<DateOnly> TodayOfAsync(Guid userId, CancellationToken ct)
    {
        var zone = await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).SingleAsync(ct);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), PolicyPeople.Zone(zone)).DateTime);
    }

    private async Task LinkThreadAsync(TriggerEvent trigger, MailThreadLink? link, CancellationToken ct)
    {
        if (link is null)
        {
            return;
        }

        var thread = db.TriggerThreads.Local.FirstOrDefault(t => t.TriggerEventId == trigger.Id && t.ConnectionId == link.ConnectionId && t.ThreadId == link.ThreadId)
                     ?? await db.TriggerThreads.FirstOrDefaultAsync(t => t.TriggerEventId == trigger.Id && t.ConnectionId == link.ConnectionId && t.ThreadId == link.ThreadId, ct);
        if (thread is null)
        {
            db.TriggerThreads.Add(new TriggerThread
            {
                TriggerEventId = trigger.Id,
                ConnectionId = link.ConnectionId,
                UserId = link.UserId,
                ThreadId = link.ThreadId,
                SenderEmail = link.SenderEmail,
                SenderName = TrimOrNull(link.SenderName, 200),
                Subject = TrimOrNull(link.Subject, 500),
                LastInboundAt = link.LastInboundAt,
            });
        }
        else if (link.LastInboundAt > thread.LastInboundAt)
        {
            thread.LastInboundAt = link.LastInboundAt;
        }
    }

    private static string Trim(string text, int max) => text.Length > max ? text[..max] : text;

    private static string? TrimOrNull(string? text, int max) => text is null ? null : Trim(text, max);
}
