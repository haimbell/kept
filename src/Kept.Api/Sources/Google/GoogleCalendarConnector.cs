using Kept.Core.Integrations;

namespace Kept.Api.Sources.Google;

/// <summary>Google Calendar, per person: busy time and leave from their primary calendar. Read-only.</summary>
public sealed class GoogleCalendarConnector(IGoogleClient google, TimeProvider clock) : ICalendarSource
{
    public string Provider => Providers.GoogleCalendar;

    /// <summary>With a stored sync token only the changes come back; otherwise the whole window (and a new token).</summary>
    public async Task<CalendarPage> ReadCalendarAsync(ConnectorSession session, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var (creds, token) = await GoogleCredentials.AccessAsync(session, google, clock, ct);
        var syncToken = session.Cursor;
        try
        {
            return await ReadAsync(token, creds.Email, from, to, syncToken, session, ct);
        }
        catch (GoogleSyncTokenExpiredException)
        {
            return await ReadAsync(token, creds.Email, from, to, null, session, ct);
        }
    }

    private async Task<CalendarPage> ReadAsync(string token, string self, DateTimeOffset from, DateTimeOffset to, string? syncToken, ConnectorSession session, CancellationToken ct)
    {
        var items = new List<CalendarItem>();
        var removed = new List<string>();
        string? page = null;
        string? next = null;
        do
        {
            var result = await google.ListEventsAsync(token, syncToken is null ? from : null, syncToken is null ? to : null, syncToken, page, ct);
            foreach (var e in result.Items)
            {
                // Where the person works and their focus time are settings of the day, not events: never kept.
                if (e.Status == "cancelled" || e.EventType is "workingLocation" or "focusTime")
                {
                    removed.Add(e.Id);
                    continue;
                }

                var allDay = e.StartDate is not null;
                DateTimeOffset start, end;
                if (allDay)
                {
                    // All-day dates are placed at the person's midnight by the sync, which knows their zone.
                    start = new DateTimeOffset(e.StartDate!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
                    end = new DateTimeOffset((e.EndDate ?? e.StartDate.Value.AddDays(1)).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
                }
                else if (e.Start is { } s && e.End is { } en)
                {
                    (start, end) = (s, en);
                }
                else
                {
                    continue;
                }

                var others = e.Attendees
                    .Where(a => !a.Self && !a.Resource && a.Email.Length > 0 && !a.Email.Equals(self, StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Email.ToLowerInvariant())
                    .ToList();
                items.Add(new CalendarItem(e.Id, e.Summary ?? "", start, end, allDay, e.EventType == "outOfOffice",
                    e.Transparency == "transparent", others, e.HtmlLink,
                    OrganisedByOther: e.Organizer is { Self: false } o && !o.Email.Equals(self, StringComparison.OrdinalIgnoreCase)));
            }

            page = result.NextPageToken;
            next = result.NextSyncToken ?? next;
        }
        while (page is not null);

        session.Cursor = next;
        return new CalendarPage(items, removed, FullWindow: syncToken is null);
    }
}
