using Kept.Core.Organisations;

namespace Kept.Core.Calendar;

/// <summary>Busy time cached from a calendar connector: meetings, leave, holidays. Kept never moves these.</summary>
public sealed class CalendarEvent : IOrgScoped
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid OrgId { get; init; }
    public Guid UserId { get; init; }
    public Guid? ConnectionId { get; init; }

    /// <summary>The id in the source calendar, for sync.</summary>
    public string? ExternalId { get; init; }

    /// <summary>Only the person sees it; managers see "Busy".</summary>
    public required string Title { get; set; }

    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public bool AllDay { get; set; }

    /// <summary>The source calendar marks it out of office. Out of office is leave; other all-day events are notes.</summary>
    public bool OutOfOffice { get; set; }

    /// <summary>
    /// The person's say on an all-day event: true blocks the day, false doesn't, null follows the calendar
    /// (only out of office blocks). Sync never changes it.
    /// </summary>
    public bool? Blocks { get; set; }

    /// <summary>What it does to the plan. Sync and the person's override set it through <see cref="Classify"/>.</summary>
    public CalendarEventKind Kind { get; set; }

    /// <summary>Has other attendees, so it never moves.</summary>
    public bool Fixed { get; set; } = true;

    /// <summary>Whether anyone outside the org (a client) attends. Client meetings get prep and wrap-up shoulders.</summary>
    public MeetingAudience Audience { get; set; }

    public Lateness Lateness { get; set; } = Lateness.LateIsOk;
    public string? Url { get; set; }

    /// <summary>
    /// Kind from the source and the person's override: out of office is leave; an all-day event is leave when it
    /// blocks (the override, else out of office) and a note when it doesn't; anything else is a meeting.
    /// </summary>
    public void Classify()
    {
        Kind = AllDay
            ? (Blocks ?? OutOfOffice) ? CalendarEventKind.Leave : CalendarEventKind.Note
            : OutOfOffice ? CalendarEventKind.Leave : CalendarEventKind.Meeting;
        if (Kind != CalendarEventKind.Meeting)
        {
            Audience = MeetingAudience.None;
            Fixed = true;
        }
    }
}

public enum CalendarEventKind
{
    Meeting = 0,
    Leave = 1,
    Holiday = 2,

    /// <summary>An all-day event that takes no time (a birthday, a reminder, a holiday in a shared calendar): shown, never planned around.</summary>
    Note = 3,
}

public static class CalendarEventKinds
{
    /// <summary>Time the person is away: leave and holidays. Meetings take time too but the person is there; notes take none.</summary>
    public static bool IsOff(this CalendarEventKind kind) => kind is CalendarEventKind.Leave or CalendarEventKind.Holiday;
}

public enum MeetingAudience
{
    /// <summary>Only the person (a hold or a focus block from their calendar).</summary>
    None = 0,
    Internal = 1,
    Client = 2,
}

/// <summary>The block type's lateness rule: client meetings are "be on time", internal ones "late is OK".</summary>
public enum Lateness
{
    LateIsOk = 0,
    BeOnTime = 1,
}
