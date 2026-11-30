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

    /// <summary>The day the company week starts on, as an admin set it. Null: the first day of <see cref="Week"/>.</summary>
    public DayOfWeek? WeekStartsOn { get; set; }

    /// <summary>
    /// The day weeks start on for everyone who hasn't chosen their own: the admin's choice, or the first working day of
    /// the company week (Sunday for Sunday to Thursday, Monday for Monday to Friday).
    /// </summary>
    public DayOfWeek FirstDay() => WeekStartsOn ?? FirstWorkingDay();

    /// <summary>The company week's first working day: where weeks start until an admin picks a day.</summary>
    public DayOfWeek FirstWorkingDay() => WorkingPeriod.OrderedDays(Week()).FirstOrDefault(DayOfWeek.Monday);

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
