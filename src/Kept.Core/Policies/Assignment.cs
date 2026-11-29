namespace Kept.Core.Policies;

/// <summary>One person a policy task could go to, with the result of their capacity check.</summary>
/// <param name="UserId">The person.</param>
/// <param name="CanTakeInTime">The task fits before its target on their own working time, without moving fixed events.</param>
/// <param name="Away">On leave or out right now.</param>
/// <param name="LoadMinutes">Work already planned in the window, for least loaded.</param>
/// <param name="EarliestFinish">Where the dry run placed it, for "who could take it soonest".</param>
public sealed record AssignmentCandidate(Guid UserId, bool CanTakeInTime, bool Away, int LoadMinutes, DateTimeOffset? EarliestFinish = null);

/// <summary>Who gets the task; null owner is an unassigned mission.</summary>
public sealed record AssignmentDecision(Guid? OwnerId, AssignmentReason Reason);

public enum AssignmentReason
{
    /// <summary>The strategy's first choice had room.</summary>
    Strategy = 0,

    /// <summary>The first choice was away or full; their backup took it.</summary>
    Backup = 1,

    /// <summary>Nobody eligible can take it in time, or the policy says so: alert everyone eligible and the manager.</summary>
    Unassigned = 2,
}

/// <summary>
/// The assignment strategies of a response policy. Capacity first: a strategy only chooses among people who can
/// place the task before its target. Pure: the caller runs the capacity checks.
/// </summary>
public static class Assignment
{
    /// <param name="strategy">The policy's strategy.</param>
    /// <param name="preferred">For named person, CRM owner or recipient: the person, in order of preference (the CRM owner, else the recipient).</param>
    /// <param name="pool">Everyone eligible for round robin, least loaded or by role, in a stable order.</param>
    /// <param name="backupId">The policy's backup owner, else the preferred person's own backup.</param>
    /// <param name="lastAssignedId">The round robin cursor: who got the previous one.</param>
    public static AssignmentDecision Decide(
        AssignmentStrategy strategy,
        IReadOnlyList<AssignmentCandidate> preferred,
        IReadOnlyList<AssignmentCandidate> pool,
        AssignmentCandidate? backup,
        Guid? lastAssignedId)
    {
        if (strategy == AssignmentStrategy.Unassigned)
        {
            return new AssignmentDecision(null, AssignmentReason.Unassigned);
        }

        static bool Ok(AssignmentCandidate c) => c.CanTakeInTime && !c.Away;

        AssignmentCandidate? chosen = strategy switch
        {
            AssignmentStrategy.NamedPerson or AssignmentStrategy.CrmOwner => preferred.FirstOrDefault(Ok),
            // Nobody else can answer a message sent to someone: theirs, room or not.
            AssignmentStrategy.Recipient => preferred.FirstOrDefault(),
            AssignmentStrategy.RoundRobin => RoundRobin(pool.Where(Ok).ToList(), pool, lastAssignedId),
            AssignmentStrategy.LeastLoaded or AssignmentStrategy.ByRole => pool.Where(Ok).OrderBy(c => c.LoadMinutes).ThenBy(c => c.EarliestFinish ?? DateTimeOffset.MaxValue).FirstOrDefault(),
            _ => null,
        };
        if (chosen is not null)
        {
            return new AssignmentDecision(chosen.UserId, AssignmentReason.Strategy);
        }

        if (backup is not null && Ok(backup))
        {
            return new AssignmentDecision(backup.UserId, AssignmentReason.Backup);
        }

        return new AssignmentDecision(null, AssignmentReason.Unassigned);
    }

    /// <summary>The next person after the cursor, in the pool's order, who has room.</summary>
    private static AssignmentCandidate? RoundRobin(List<AssignmentCandidate> able, IReadOnlyList<AssignmentCandidate> pool, Guid? last)
    {
        if (able.Count == 0)
        {
            return null;
        }

        var start = last is { } id ? pool.ToList().FindIndex(c => c.UserId == id) + 1 : 0;
        for (var i = 0; i < pool.Count; i++)
        {
            var next = pool[(start + i) % pool.Count];
            if (able.Contains(next))
            {
                return next;
            }
        }

        return able[0];
    }
}
