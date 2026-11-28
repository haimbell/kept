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
    public CalendarEventKind Kind { get; set; }

    /// <summary>Has other attendees, so it never moves.</summary>
    public bool Fixed { get; set; } = true;

    /// <summary>Whether anyone outside the org (a client) attends. Client meetings get prep and wrap-up shoulders.</summary>
    public MeetingAudience Audience { get; set; }

    public Lateness Lateness { get; set; } = Lateness.LateIsOk;
    public string? Url { get; set; }
}

public enum CalendarEventKind
{
    Meeting = 0,
    Leave = 1,
    Holiday = 2,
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
