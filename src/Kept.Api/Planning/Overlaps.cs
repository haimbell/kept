using Kept.Core.Calendar;
using Kept.Core.Scheduling;

namespace Kept.Api.Planning;

/// <summary>Something a pinned block sits on. kind: meeting, leave, holiday (calendar events) or block (another pinned block).</summary>
public sealed record OverlapDto(string Kind, Guid Id, string Title, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// What a block the person placed by hand lands on: their calendar's meetings, time off and holidays, and their other
/// pinned blocks. Kept allows it (the person decided) but says so, and the views mark the block. Unpinned blocks are
/// placed by Kept around all of these, so only pinned ones can overlap.
/// </summary>
public static class Overlaps
{
    /// <summary>One of the person's pinned blocks: its id when it is saved, its work and where it is.</summary>
    public sealed record Pinned(Guid? Id, Guid? TaskId, Guid? RecurringId, DateTimeOffset Start, DateTimeOffset End);

    public static List<OverlapDto> Find(DateTimeOffset start, DateTimeOffset end, PlanInputs inputs, IEnumerable<Pinned> pinned, Guid? except = null)
    {
        var at = new Interval(start, end);
        bool Hits(DateTimeOffset s, DateTimeOffset e) => s < at.End && e > at.Start;
        var result = inputs.Events.Where(e => e.Kind != CalendarEventKind.Note && Hits(e.Start, e.End)).OrderBy(e => e.Start)
            .Select(e => new OverlapDto(Kind(e.Kind), e.Id, e.Title, e.Start, e.End)).ToList();

        foreach (var b in pinned.Where(b => b.Id is { } id && id != except && Hits(b.Start, b.End)).OrderBy(b => b.Start))
        {
            var title = b.TaskId is { } t && inputs.Tasks.TryGetValue(t, out var task) ? task.Title
                : b.RecurringId is { } r && inputs.Recurring.TryGetValue(r, out var rec) ? rec.Title
                : null;
            // Work that is no longer open loses its blocks on the next plan: nothing to warn about.
            if (title is not null)
            {
                result.Add(new OverlapDto("block", b.Id!.Value, title, b.Start, b.End));
            }
        }

        return result;
    }

    /// <summary>The pinned blocks of a plan.</summary>
    public static IEnumerable<Pinned> Of(SchedulePlan plan) =>
        plan.Blocks.Where(b => b.Pinned).Select(b => new Pinned(b.ExistingId, b.TaskId, b.RecurringId, b.Start, b.End));

    /// <summary>The pinned blocks saved for the week, before it is planned.</summary>
    public static IEnumerable<Pinned> Of(PlanInputs inputs) =>
        inputs.Blocks.Where(b => b.Pinned).Select(b => new Pinned(b.Id, b.WorkItemId, b.RecurringWorkId, b.Start, b.End));

    private static string Kind(CalendarEventKind kind) => kind switch
    {
        CalendarEventKind.Leave => "leave",
        CalendarEventKind.Holiday => "holiday",
        _ => "meeting",
    };
}
