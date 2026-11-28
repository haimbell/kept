namespace Kept.Core.Planning;

/// <summary>
/// Moving work: inside the company's window (the deadline, or the time the person committed to) a move needs no
/// reason and alerts nobody. Past it, the move still happens, but the person gives a one-tap reason first and the
/// manager sees it with the new time.
/// </summary>
public static class MoveReasons
{
    public const string OutOfOffice = "outOfOffice";
    public const string WaitingOnSomeone = "waitingOnSomeone";
    public const string AgreedWithManager = "agreedWithManager";
    public const string Other = "other";
    public const int MaxNoteLength = 300;

    public static readonly IReadOnlyList<string> All = [OutOfOffice, WaitingOnSomeone, AgreedWithManager, Other];

    /// <summary>Where the window ends: the hard deadline, else an open commitment's due time. Null: no window, any move is fine.</summary>
    public static DateTimeOffset? WindowEnd(DateTimeOffset? deadlineAt, DateTimeOffset? commitmentDueAt) => deadlineAt ?? commitmentDueAt;

    /// <summary>Whether work placed until <paramref name="newEnd"/> breaks the window.</summary>
    public static bool IsPastWindow(DateTimeOffset newEnd, DateTimeOffset? windowEnd) => windowEnd is { } end && newEnd > end;

    /// <summary>Null when the reason is acceptable for the move; otherwise what is wrong.</summary>
    public static string? Validate(bool pastWindow, string? code, string? note)
    {
        if (note?.Length > MaxNoteLength)
        {
            return $"Keep the note to {MaxNoteLength} characters.";
        }

        if (!pastWindow)
        {
            return code is null || All.Contains(code) ? null : "Unknown reason.";
        }

        if (code is null || !All.Contains(code))
        {
            return "This is past the window: pick a reason (out of office, waiting on someone, agreed with manager, or other).";
        }

        return code == Other && string.IsNullOrWhiteSpace(note) ? "Say in a few words why." : null;
    }
}
