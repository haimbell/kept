using Kept.Core.Organisations;

namespace Kept.Core.People;

/// <summary>
/// Time a person keeps for themselves (lunch, school pickup), or a known constant a manager sets for a team
/// (Friday team lunch). Kept reserves room for it and plans around it.
/// <para>
/// Privacy by construction: there are deliberately no created/updated timestamps, the id is a random
/// (not time-ordered) GUID, and no PlanEvent is written for constants, so nobody, managers included, can
/// tell when one was set or changed. Only the owner sees <see cref="Name"/>; others see what
/// <see cref="ManagerSees"/> allows.
/// </para>
/// </summary>
public sealed class Constant : IOrgScoped
{
    public const int MaxDurationMinutes = 8 * 60;

    // Random v4 on purpose: a v7 id would leak when the constant was created.
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid OrgId { get; init; }

    /// <summary>The person it belongs to; null for a team constant.</summary>
    public Guid? OwnerId { get; init; }

    /// <summary>The team a manager set it for; null for a personal constant.</summary>
    public Guid? TeamId { get; init; }

    public required string Name { get; set; }

    /// <summary>The weekdays it applies to.</summary>
    public List<DayOfWeek> Days { get; set; } = [];

    /// <summary>How much room to keep ("about 45 min").</summary>
    public int DurationMinutes { get; set; }

    /// <summary>Optional window it must fall in ("somewhere between 12:00 and 14:00"). Both or neither.
    /// A window as long as the duration is a fixed time (15:30–16:15).</summary>
    public TimeOnly? WindowStart { get; set; }
    public TimeOnly? WindowEnd { get; set; }

    public ConstantVisibility ManagerSees { get; set; } = ConstantVisibility.Unnamed;

    /// <summary>What it is for, in the owner's words. Only the owner sees it (a team constant's, its team).</summary>
    public string? Note { get; set; }

    /// <summary>A link that goes with it (the gym's timetable, the team lunch doc). Optional, http(s) only.</summary>
    public string? Link { get; set; }

    /// <summary>
    /// One day the owner skips it ("not today"): no room is kept that day. A single date, not a list, so skipping
    /// never builds up a history; skipping another day replaces it. Personal constants only: a team constant is
    /// shared, so skipping it here would skip it for everyone.
    /// </summary>
    public DateOnly? SkippedOn { get; set; }

    /// <summary>
    /// Days it sits somewhere else ("lunch at 13:30 on Tuesday"): a fixed start and length for one date, the person's
    /// own drag on the calendar. Only today and later are kept (see <see cref="PruneOverrides"/>), so like
    /// <see cref="SkippedOn"/> this never builds up a history. Personal constants only.
    /// </summary>
    public List<ConstantOverride> Overrides { get; set; } = [];

    /// <summary>How many days ahead can be moved: this week and next, as for skipping.</summary>
    public const int OverrideDaysAhead = 14;

    /// <summary>The override for one date, if any.</summary>
    public ConstantOverride? OverrideOn(DateOnly date) => Overrides.FirstOrDefault(o => o.Date == date);

    /// <summary>Drops overrides for days before <paramref name="today"/>: nothing remembers where it used to be.</summary>
    public void PruneOverrides(DateOnly today) => Overrides.RemoveAll(o => o.Date < today);
}

/// <summary>Where a constant sits on one date instead of its usual window: from <see cref="Start"/>, for <see cref="DurationMinutes"/>.</summary>
public sealed class ConstantOverride
{
    public DateOnly Date { get; set; }
    public TimeOnly Start { get; set; }
    public int DurationMinutes { get; set; }
}

/// <summary>What a manager sees of someone's constant.</summary>
public enum ConstantVisibility
{
    /// <summary>"Constant · Lunch".</summary>
    Name = 0,

    /// <summary>"Constant", without the name.</summary>
    Unnamed = 1,

    /// <summary>Plain busy time.</summary>
    Busy = 2,
}
