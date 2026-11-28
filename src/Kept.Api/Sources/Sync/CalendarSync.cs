using Kept.Api.Sources.Policies;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Sources.Sync;

/// <summary>
/// A person's calendar into <see cref="CalendarEvent"/>: meetings (client or internal by their attendees), leave
/// (out of office, busy all-day) and holds. Client meetings are "be on time". Free time and focus blocks are skipped.
/// Meetings with others in the next two days are also signals, so the Incoming feed shows what the calendar brought.
/// </summary>
public sealed class CalendarSync(KeptDbContext db, ClientResolver clients, ISignalSink sink, TimeProvider clock)
{
    public const int PastDays = 7;
    public const int AheadDays = 35;

    /// <summary>Meetings starting within this window are reported as signals (once each).</summary>
    public static readonly TimeSpan SignalAhead = TimeSpan.FromDays(2);

    public async Task SyncAsync(Connection connection, ICalendarSource source, ConnectorSession session, CancellationToken ct)
    {
        var userId = connection.UserId ?? throw new InvalidOperationException("A calendar belongs to a person.");
        var zoneId = await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).SingleAsync(ct);
        var zone = PolicyPeople.Zone(zoneId);
        var now = clock.GetUtcNow();
        var (from, to) = (now.AddDays(-PastDays), now.AddDays(AheadDays));

        var page = await source.ReadCalendarAsync(session, from, to, ct);
        await clients.LoadAsync(ct);

        var stored = await db.CalendarEvents.Where(e => e.ConnectionId == connection.Id).ToListAsync(ct);
        var byId = stored.Where(e => e.ExternalId is not null).ToDictionary(e => e.ExternalId!);
        var seen = new HashSet<string>();

        foreach (var item in page.Items)
        {
            seen.Add(item.ExternalId);
            var (start, end) = item.AllDay
                ? (PlanningCalendar.At(DateOnly.FromDateTime(item.Start.UtcDateTime), TimeOnly.MinValue, zone), PlanningCalendar.At(DateOnly.FromDateTime(item.End.UtcDateTime), TimeOnly.MinValue, zone))
                : (item.Start.ToUniversalTime(), item.End.ToUniversalTime());
            var skip = item.Free || end <= start || end < from || start > to;
            if (skip)
            {
                if (byId.Remove(item.ExternalId, out var gone)) db.CalendarEvents.Remove(gone);
                continue;
            }

            var leave = item.OutOfOffice || item.AllDay;
            var audience = leave ? MeetingAudience.None : Audience(item.OtherAttendees);
            if (!byId.TryGetValue(item.ExternalId, out var e))
            {
                e = new CalendarEvent { UserId = userId, ConnectionId = connection.Id, ExternalId = item.ExternalId, Title = "" };
                db.CalendarEvents.Add(e);
                byId[item.ExternalId] = e;
            }

            e.Title = item.Title.Length > 300 ? item.Title[..300] : item.Title;
            e.Start = start;
            e.End = end;
            e.AllDay = item.AllDay;
            e.Kind = leave ? CalendarEventKind.Leave : CalendarEventKind.Meeting;
            e.Fixed = leave || item.OtherAttendees.Count > 0;
            e.Audience = audience;
            e.Lateness = audience == MeetingAudience.Client ? Lateness.BeOnTime : Lateness.LateIsOk;
            e.Url = item.Url;
        }

        foreach (var id in page.Removed)
        {
            if (byId.Remove(id, out var gone)) db.CalendarEvents.Remove(gone);
        }

        await SignalMeetingsAsync(connection, userId, byId.Values, now, ct);

        if (page.FullWindow)
        {
            // A full read is the truth for its window: anything not in it was deleted at the source.
            foreach (var gone in byId.Values.Where(e => e.ExternalId is not null && !seen.Contains(e.ExternalId) && e.End > from && e.Start < to))
            {
                db.CalendarEvents.Remove(gone);
            }
        }
    }

    private async Task SignalMeetingsAsync(Connection connection, Guid userId, IEnumerable<CalendarEvent> events, DateTimeOffset now, CancellationToken ct)
    {
        var soon = events.Where(e => e.Kind == CalendarEventKind.Meeting && e.Audience != MeetingAudience.None && e.ExternalId is not null
                                     && e.End > now && e.Start < now + SignalAhead).ToList();
        if (soon.Count == 0)
        {
            return;
        }

        var ids = soon.Select(e => e.ExternalId!).ToList();
        var known = (await db.IncomingSignals.AsNoTracking().Where(x => x.ConnectionId == connection.Id && ids.Contains(x.ExternalId)).Select(x => x.ExternalId).ToListAsync(ct)).ToHashSet();
        foreach (var e in soon.Where(e => !known.Contains(e.ExternalId!)).OrderBy(e => e.Start))
        {
            await sink.UpsertAsync(new Signal
            {
                UserId = userId,
                Provider = connection.Provider,
                Kind = SignalKind.Meeting,
                ExternalId = e.ExternalId!,
                ConnectionId = connection.Id,
                Url = e.Url,
                Title = e.Title,
                OccurredAt = e.Start,
                DueAt = e.Start,
                Hints = new Dictionary<string, string> { [SignalHints.Audience] = e.Audience == MeetingAudience.Client ? "client" : "internal" },
            }, ct);
        }
    }

    /// <summary>Client when any attendee is a known client; internal when others attend; none for a solo hold.</summary>
    private MeetingAudience Audience(IReadOnlyList<string> attendees)
    {
        if (attendees.Count == 0)
        {
            return MeetingAudience.None;
        }

        return attendees.Any(a => clients.Resolve(a).IsClient) ? MeetingAudience.Client : MeetingAudience.Internal;
    }
}
