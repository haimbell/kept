using Kept.Core.People;

namespace Kept.Core.Organisations;

/// <summary>
/// The tenant. v1 runs one organisation per install; a solo user is an organisation of one.
/// </summary>
public sealed class Organisation
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public OrgMode Mode { get; set; }
    public required string TimeZone { get; set; }
    public required string DefaultLanguage { get; set; }

    /// <summary>
    /// Company hours as saved: the clock for unassigned work and the default for new people. Empty until someone sets
    /// them (an initial value here would be loaded twice: EF adds the stored periods to it); read them through <see cref="Week"/>.
    /// </summary>
    public List<WorkingPeriod> BusinessHours { get; set; } = [];

    /// <summary>
    /// The company week in use: the hours saved for it, or while they are still Kept's Monday-to-Friday default, the
    /// usual week where the company is (Asia/Jerusalem → Sunday to Thursday).
    /// </summary>
    public List<WorkingPeriod> Week() =>
        BusinessHours.Count == 0 || WorkingPeriod.IsDefault(BusinessHours) ? WorkingPeriod.DefaultWeek(TimeZone) : BusinessHours;

    /// <summary>Default context switch cost, in minutes, when a context has none of its own.</summary>
    public int DefaultSwitchCostMinutes { get; set; } = 10;

    /// <summary>Monthly AI budget for the whole org, in the price table's currency. Null means no cap.</summary>
    public decimal? MonthlyAiBudget { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public enum OrgMode
{
    Organisation = 0,
    Solo = 1,
}
