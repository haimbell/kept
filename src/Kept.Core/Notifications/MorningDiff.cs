namespace Kept.Core.Notifications;

public enum PlanChangeKind
{
    /// <summary>On today at another time than the snapshot said (a task's block or a meeting).</summary>
    Moved = 0,

    /// <summary>New since the snapshot and on today; tasks are grouped by where they came from.</summary>
    New = 1,

    /// <summary>Due today, and new or newly due.</summary>
    Due = 2,

    /// <summary>A meeting added for today.</summary>
    NewMeeting = 3,

    /// <summary>A meeting that was on today is gone.</summary>
    Cancelled = 4,

    /// <summary>A task that was on today moved to another day, or off the plan.</summary>
    MovedAway = 5,
}

/// <summary>One change as the morning message says it. <see cref="Count"/> is above 1 only for grouped new tasks.</summary>
public sealed record PlanChange(PlanChangeKind Kind, string Title, DateTimeOffset? At, string? Source, int Count = 1);

/// <summary>
/// Compares today's plan with the snapshot of what the person last saw. Only today matters: what is on today now and
/// what the snapshot had on today. Things the snapshot had no time for (planned beyond its week) aren't reported as
/// moved, so a new week doesn't read as everything changing. No snapshot: nothing to compare, so no changes.
/// </summary>
public static class MorningDiff
{
    public static List<PlanChange> Compute(IReadOnlyCollection<PlanEntry>? previous, IReadOnlyCollection<PlanEntry> current, DateOnly today, TimeZoneInfo zone)
    {
        if (previous is null)
        {
            return [];
        }

        bool OnToday(DateTimeOffset? at) => at is { } x && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x, zone).DateTime) == today;
        var before = previous.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        var now = current.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<PlanChange>();
        var fresh = new List<PlanEntry>();

        foreach (var e in current.Where(e => OnToday(e.Start) || (!e.Meeting && OnToday(e.Due))).OrderBy(e => e.Start ?? e.Due))
        {
            if (!before.TryGetValue(e.Key, out var was))
            {
                if (e.Meeting)
                {
                    changes.Add(new PlanChange(PlanChangeKind.NewMeeting, e.Title, e.Start, null));
                }
                else if (OnToday(e.Due))
                {
                    changes.Add(new PlanChange(PlanChangeKind.Due, e.Title, e.Due, e.Source));
                }
                else
                {
                    fresh.Add(e);
                }
            }
            else if (OnToday(e.Start) && was.Start is { } then && then != e.Start)
            {
                changes.Add(new PlanChange(PlanChangeKind.Moved, e.Title, e.Start, e.Source));
            }
            else if (!e.Meeting && OnToday(e.Due) && was.Due != e.Due)
            {
                changes.Add(new PlanChange(PlanChangeKind.Due, e.Title, e.Due, e.Source));
            }
        }

        // New tasks, one line per source: "2 new from Gmail".
        changes.AddRange(fresh.GroupBy(e => e.Source).Select(g => new PlanChange(PlanChangeKind.New, g.First().Title, g.First().Start, g.Key, g.Count())));

        foreach (var was in previous.Where(e => OnToday(e.Start)).OrderBy(e => e.Start))
        {
            var still = now.GetValueOrDefault(was.Key);
            if (still is null)
            {
                // A task that is gone was done or dropped: not news. A meeting that is gone was cancelled.
                if (was.Meeting)
                {
                    changes.Add(new PlanChange(PlanChangeKind.Cancelled, was.Title, was.Start, null));
                }
            }
            else if (!OnToday(still.Start) && (still.Meeting || !OnToday(still.Due)))
            {
                changes.Add(new PlanChange(still.Meeting ? PlanChangeKind.Moved : PlanChangeKind.MovedAway, still.Title, still.Start, still.Source));
            }
        }

        // What reads first: what moved, then what's new, then what's due, then the rest.
        return [.. changes.OrderBy(c => c.Kind switch
        {
            PlanChangeKind.Moved => 0,
            PlanChangeKind.New => 1,
            PlanChangeKind.Due => 2,
            PlanChangeKind.NewMeeting => 3,
            PlanChangeKind.Cancelled => 4,
            _ => 5,
        })];
    }

    /// <summary>The first thing on today still ahead (a block or a meeting), for "your first block is at 09:30".</summary>
    public static PlanEntry? First(IReadOnlyCollection<PlanEntry> current, DateOnly today, TimeZoneInfo zone, DateTimeOffset now) =>
        current.Where(e => e.Start is { } s && s >= now.AddMinutes(-5) && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s, zone).DateTime) == today)
            .OrderBy(e => e.Start).FirstOrDefault();
}
