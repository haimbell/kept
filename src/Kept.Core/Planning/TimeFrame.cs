using System.Globalization;
using Kept.Core.Organisations;
using Kept.Core.Scheduling;

namespace Kept.Core.Planning;

/// <summary>
/// The time frame of a task someone gave a person: by when it has to be placed. A promise the person made (their
/// commitment) comes first, then the target, then the deadline; without any date it is the horizon: today, or the
/// current working week. A start date moves the horizon with it: "this week, from Monday the 4th" is that week.
/// </summary>
public static class TimeFrame
{
    /// <summary>When the frame ends; null when there is none, or it is already over (late work is planned as soon as it fits).</summary>
    public static DateTimeOffset? EndOf(WorkItem item, DateTimeOffset? committedDue, DateTimeOffset now, DayOfWeek firstDay, TimeZoneInfo zone)
    {
        var start = StartOf(item, now);
        if ((committedDue ?? item.TargetAt ?? item.DeadlineAt) is { } due)
        {
            return due > start ? due : null;
        }

        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime);
        return item.Horizon switch
        {
            Horizon.Today => PlanningCalendar.At(day.AddDays(1), TimeOnly.MinValue, zone),
            Horizon.ThisWeek => PlanningCalendar.At(PlanningCalendar.WeekStart(day, firstDay).AddDays(7), TimeOnly.MinValue, zone),
            _ => null,
        };
    }

    public static DateTimeOffset StartOf(WorkItem item, DateTimeOffset now) => item.NotBefore is { } from && from > now ? from : now;

    /// <summary>What the frame was worked out from: while it is unchanged, a frame that was missed stays the one that was missed.</summary>
    public static string Basis(WorkItem item, DateTimeOffset? committedDue)
    {
        static string At(DateTimeOffset? at) => at?.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) ?? "-";
        return $"{(int)item.Horizon}|{At(item.TargetAt)}|{At(item.DeadlineAt)}|{At(item.NotBefore)}|{At(committedDue)}";
    }
}

/// <summary>
/// A task someone gave a person that can't be placed in its <see cref="TimeFrame"/>. Whoever gave it is told once, with
/// the reason and the first slot that works, and the task stays unplaced until they choose (or it fits after all).
/// Holds the reason only: never the person's other work, nor what their time off is.
/// </summary>
public sealed class FrameMiss : IOrgScoped
{
    public const int MaxBasisLength = 120;

    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid WorkItemId { get; init; }

    /// <summary>Who gave the task, and is asked.</summary>
    public Guid UserId { get; init; }

    /// <summary>Whose plan it doesn't fit.</summary>
    public Guid OwnerId { get; init; }

    public DateTimeOffset FrameEnd { get; set; }

    /// <summary><see cref="TimeFrame.Basis"/> when it was missed.</summary>
    public required string Basis { get; set; }

    public FrameMissReason Reason { get; set; }

    /// <summary>Away: the first day the person works again.</summary>
    public DateOnly? AwayUntil { get; set; }

    /// <summary>The first slot that works after the frame; null when none was found in the weeks Kept looks at.</summary>
    public DateTimeOffset? SuggestedStart { get; set; }
    public DateTimeOffset? SuggestedEnd { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the reason and the suggestion were last worked out.</summary>
    public DateTimeOffset CheckedAt { get; set; }

    /// <summary>It fits after all. If it stops fitting again before an answer, the same row is shown again, without a second notification.</summary>
    public DateTimeOffset? ClearedAt { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }
    public FrameMissAnswer? Answer { get; set; }
}

public enum FrameMissReason
{
    /// <summary>The time is taken.</summary>
    NoRoom = 0,

    /// <summary>It would fit if the person weren't off.</summary>
    Away = 1,
}

public enum FrameMissAnswer
{
    /// <summary>Plan it at the suggested date.</summary>
    PlanThen = 0,

    /// <summary>Plan it on another date.</summary>
    PickDate = 1,

    /// <summary>Give it to someone else.</summary>
    GiveTo = 2,
}
