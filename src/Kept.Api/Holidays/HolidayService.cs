using Kept.Api.Teams;
using Kept.Core.Calendar;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Holidays;

/// <summary>
/// Public holidays per country (issue #162): fetches each country's list for this year and next for the countries
/// people work from, and gives everyone the days their company keeps off as Holiday events in their calendar. Those
/// events have no connection, so calendar sync never touches them, and the planner, Team and Person screens see them
/// like any other time off. Runs in the current org's scope.
/// </summary>
public sealed class HolidayService(KeptDbContext db, IHolidaySource source, HolidayMemo memo, TimeProvider clock, ILogger<HolidayService> log)
{
    public static string? CountryOf(KeptUser user) => CountryOf(user.Country, user.TimeZone);

    public static string? CountryOf(string? country, string timeZone) => country ?? Countries.FromTimeZone(timeZone);

    /// <summary>Fetches the lists that aren't stored yet for the countries in use. False when the source couldn't be reached.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct)
    {
        var orgId = db.CurrentOrgId ?? throw new InvalidOperationException("No org in scope.");
        var org = await db.Organisations.AsNoTracking().SingleAsync(o => o.Id == orgId, ct);
        var year = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TeamLoadService.Zone(org.TimeZone)).Year;
        var countries = await CountriesInUseAsync(ct);
        var stored = await db.PublicHolidays.Where(h => !h.Manual).Select(h => new { h.Country, h.Date.Year }).Distinct().ToListAsync(ct);
        var ok = true;
        foreach (var country in countries)
        {
            foreach (var y in new[] { year, year + 1 })
            {
                if (stored.Any(s => s.Country == country && s.Year == y)
                    || (memo.Tried.TryGetValue((orgId, country, y), out var at) && clock.GetUtcNow() - at < TimeSpan.FromDays(1)))
                {
                    continue;
                }

                try
                {
                    var days = await source.HolidaysAsync(country, y, ct);
                    memo.Tried[(orgId, country, y)] = clock.GetUtcNow();
                    var have = await db.PublicHolidays.Where(h => h.Country == country && h.Date.Year == y).Select(h => h.Date).ToListAsync(ct);
                    db.PublicHolidays.AddRange(days.Where(d => !have.Contains(d.Date)).Select(d => new PublicHoliday
                    {
                        OrgId = orgId, Country = country, Date = d.Date, Name = d.Name, LocalName = d.LocalName,
                        Off = d.Public && Countries.OffByDefault(country),
                    }));
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
                {
                    // Offline or the source is down: try again on the next run; what is stored still applies.
                    log.LogWarning(ex, "Couldn't fetch public holidays for {Country} {Year}", country, y);
                    ok = false;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return ok;
    }

    /// <summary>
    /// Brings everyone's holiday events in line with their country and the days kept off: adds the missing ones,
    /// moves them when a time zone changed, and removes the ones no longer off. A person's own "I work that day"
    /// (<see cref="CalendarEvent.Blocks"/>) is kept.
    /// </summary>
    public async Task ApplyAsync(CancellationToken ct)
    {
        var orgId = db.CurrentOrgId ?? throw new InvalidOperationException("No org in scope.");
        var people = await db.Users.AsNoTracking().Where(u => u.OrgId == orgId).Select(u => new { u.Id, u.Country, u.TimeZone }).ToListAsync(ct);
        var off = (await db.PublicHolidays.AsNoTracking().Where(h => h.Off).ToListAsync(ct)).ToLookup(h => h.Country);

        var wanted = new Dictionary<(Guid, string), (PublicHoliday Day, DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var p in people)
        {
            if (CountryOf(p.Country, p.TimeZone) is not { } country)
            {
                continue;
            }

            var zone = TeamLoadService.Zone(p.TimeZone);
            foreach (var day in off[country])
            {
                wanted[(p.Id, Countries.EventId(country, day.Date))] =
                    (day, PlanningCalendar.At(day.Date, TimeOnly.MinValue, zone), PlanningCalendar.At(day.Date.AddDays(1), TimeOnly.MinValue, zone));
            }
        }

        var existing = await db.CalendarEvents
            .Where(e => e.ConnectionId == null && e.ExternalId != null && e.ExternalId.StartsWith(Countries.HolidayPrefix))
            .ToListAsync(ct);
        foreach (var e in existing)
        {
            if (!wanted.Remove((e.UserId, e.ExternalId!), out var w))
            {
                db.CalendarEvents.Remove(e);
                continue;
            }

            if (e.Start != w.Start || e.End != w.End || e.Title != w.Day.Name)
            {
                (e.Start, e.End, e.Title) = (w.Start, w.End, w.Day.Name);
            }
        }

        foreach (var ((userId, externalId), w) in wanted)
        {
            var e = new CalendarEvent { OrgId = orgId, UserId = userId, ExternalId = externalId, Title = w.Day.Name, Start = w.Start, End = w.End, AllDay = true };
            e.Classify();
            db.CalendarEvents.Add(e);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The countries people work from, in code order.</summary>
    public async Task<List<string>> CountriesInUseAsync(CancellationToken ct)
    {
        var orgId = db.CurrentOrgId;
        var people = await db.Users.AsNoTracking().Where(u => u.OrgId == orgId).Select(u => new { u.Country, u.TimeZone }).ToListAsync(ct);
        return [.. people.Select(p => CountryOf(p.Country, p.TimeZone)).OfType<string>().Distinct().Order()];
    }

    /// <summary>The countries the source covers, fetched once per run of the app. Empty when it can't be reached.</summary>
    public async Task<IReadOnlyList<HolidayCountry>> AvailableAsync(CancellationToken ct)
    {
        if (memo.Countries is { } known)
        {
            return known;
        }

        try
        {
            return memo.Countries = await source.CountriesAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            log.LogWarning(ex, "Couldn't fetch the public holiday countries");
            return [];
        }
    }
}
