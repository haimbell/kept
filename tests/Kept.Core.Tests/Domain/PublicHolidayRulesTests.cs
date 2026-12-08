using Kept.Core.Calendar;

namespace Kept.Core.Tests.Domain;

public sealed class PublicHolidayRulesTests
{
    private static readonly Guid Maya = Guid.NewGuid();
    private static readonly DateTimeOffset Christmas = new(2026, 12, 25, 0, 0, 0, TimeSpan.FromHours(1));

    private static CalendarEvent Event(string title, DateTimeOffset start, int days, string? externalId = null, bool outOfOffice = false)
    {
        var e = new CalendarEvent { UserId = Maya, Title = title, Start = start, End = start.AddDays(days), AllDay = true, ExternalId = externalId, OutOfOffice = outOfOffice };
        e.Classify();
        return e;
    }

    [Fact]
    public void Keptʼs_holiday_replaces_the_same_day_from_their_calendar_but_not_longer_leave()
    {
        var kept = Event("Christmas Day", Christmas, 1, Countries.EventId("MT", new DateOnly(2026, 12, 25)));
        var google = Event("Christmas Day", Christmas, 1);
        var ooo = Event("Out of office", Christmas, 1, outOfOffice: true);
        var week = Event("Holiday in Rome", Christmas.AddDays(-2), 7, outOfOffice: true);

        var kept2 = PublicHolidayRules.KeptWins([google, kept, ooo, week]);

        Assert.Equal([kept, week], kept2);
        Assert.Equal(CalendarEventKind.Holiday, kept.Kind);
    }
}
