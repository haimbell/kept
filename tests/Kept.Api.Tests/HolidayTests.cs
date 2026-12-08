using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Holidays;
using Kept.Core.Calendar;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>
/// Public holidays per country (issue #162): people get their country's days off without adding them to their own
/// calendar; the admin decides which days the company keeps. Its own fixture: it changes people's countries.
/// </summary>
public sealed class HolidayTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026.
    private static readonly DateTimeOffset Thursday = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Lists()
    {
        factory.Clock.Set(Thursday);
        factory.Holidays.Lists[("MT", 2026)] =
        [
            new(new DateOnly(2026, 12, 8), "Immaculate Conception", "Il-Kunċizzjoni", true),
            new(new DateOnly(2026, 12, 13), "Republic Day", "Jum ir-Repubblika", true),
            new(new DateOnly(2026, 12, 25), "Christmas Day", "Il-Milied", true),
        ];
        factory.Holidays.Lists[("UA", 2026)] = [new(new DateOnly(2026, 12, 25), "Christmas Day", "Різдво Христове", true)];
        factory.Holidays.Lists[("PH", 2026)] = [new(new DateOnly(2026, 12, 30), "Rizal Day", null, true)];
        // Every list from the start: a year fetched empty isn't fetched again that day, whichever test runs first.
        factory.Holidays.Lists[("MT", 2027)] = [new(new DateOnly(2027, 1, 1), "New Year's Day", null, true), new(new DateOnly(2027, 3, 19), "Feast of St Joseph", null, true)];
    }

    private static async Task<JsonElement> Page(HttpClient admin) => await admin.GetFromJsonAsync<JsonElement>("/api/admin/holidays", Ct);

    private static JsonElement Country(JsonElement page, string code) =>
        page.GetProperty("countries").EnumerateArray().Single(c => c.GetProperty("code").GetString() == code);

    private static JsonElement Day(JsonElement country, string date) =>
        country.GetProperty("holidays").EnumerateArray().Single(h => h.GetProperty("date").GetString() == date);

    private Task<List<string>> HolidaysOf(Guid userId) =>
        factory.AsOrgAsync((db, _) => db.CalendarEvents.Where(e => e.UserId == userId && e.Kind == CalendarEventKind.Holiday && e.Start < new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero))
            .OrderBy(e => e.Start).Select(e => e.Title).ToListAsync(Ct));

    [Fact]
    public async Task People_get_their_countrys_holidays_and_the_admin_decides_which_are_off()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (_, maya) = await factory.MemberAsync("maya.holidays@example.com");

        // Maya's time zone is Europe/Malta: she works from Malta and gets its holidays, nothing added by her.
        var page = await Page(admin);
        var malta = Country(page, "MT");
        Assert.Equal("Malta", malta.GetProperty("name").GetString());
        Assert.Contains(malta.GetProperty("people").EnumerateArray(), p => p.GetProperty("id").GetGuid() == maya);
        Assert.True(Day(malta, "2026-12-13").GetProperty("off").GetBoolean());
        Assert.Equal(["Immaculate Conception", "Republic Day", "Christmas Day"], await HolidaysOf(maya));

        // A whole day in her time zone, shown as time off on her Person page.
        var off = await admin.GetFromJsonAsync<JsonElement>($"/api/people/{maya}/time-off", Ct);
        Assert.Contains(off.GetProperty("periods").EnumerateArray(), p => p.GetProperty("from").GetString() == "2026-12-08" && p.GetProperty("wholeDays").GetBoolean());

        // The company works on Republic Day.
        var id = Day(malta, "2026-12-13").GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/admin/holidays/{id}", new { off = false }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["Immaculate Conception", "Christmas Day"], await HolidaysOf(maya));

        // Opening the page again doesn't fetch again or tick it back.
        var calls = factory.Holidays.Calls;
        Assert.False(Day(Country(await Page(admin), "MT"), "2026-12-13").GetProperty("off").GetBoolean());
        Assert.Equal(calls, factory.Holidays.Calls);
    }

    [Fact]
    public async Task Someone_who_works_from_another_country_gets_its_holidays_and_Ukraines_start_unticked()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (_, olena) = await factory.MemberAsync("olena.holidays@example.com");
        var (_, joy) = await factory.MemberAsync("joy.holidays@example.com");

        (await admin.PutAsJsonAsync($"/api/people/{olena}/country", new { country = "ua" }, Ct)).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/people/{joy}/country", new { country = "PH" }, Ct)).EnsureSuccessStatusCode();

        // Under martial law Ukraine's holidays are working days: listed, but off only if the admin ticks them.
        var page = await Page(admin);
        Assert.False(Day(Country(page, "UA"), "2026-12-25").GetProperty("off").GetBoolean());
        Assert.Empty(await HolidaysOf(olena));
        Assert.Equal(["Rizal Day"], await HolidaysOf(joy));

        var people = await admin.GetFromJsonAsync<JsonElement>("/api/people", Ct);
        var row = people.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == olena);
        Assert.Equal(("UA", "UA"), (row.GetProperty("country").GetString(), row.GetProperty("countryInUse").GetString()));

        // Back to her time zone's country.
        (await admin.PutAsJsonAsync($"/api/people/{olena}/country", new { country = (string?)null }, Ct)).EnsureSuccessStatusCode();
        Assert.Contains("Christmas Day", await HolidaysOf(olena));
    }

    [Fact]
    public async Task An_admin_sets_the_time_zone_of_someone_abroad_and_their_week_and_holidays_follow_it()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (abbyClient, abby) = await factory.MemberAsync("abby.holidays@example.com");

        // Invited with the org's zone (Malta); she works from Manila.
        var set = await admin.PutAsJsonAsync($"/api/people/{abby}/time-zone", new { timeZone = "Asia/Manila" }, Ct);
        set.EnsureSuccessStatusCode();
        var row = await set.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("Asia/Manila", "PH"), (row.GetProperty("timeZone").GetString(), row.GetProperty("countryInUse").GetString()));
        Assert.Equal(["Rizal Day"], await HolidaysOf(abby));

        var week = await admin.GetFromJsonAsync<JsonElement>($"/api/people/{abby}/week", Ct);
        Assert.Equal("Asia/Manila", week.GetProperty("timeZone").GetString());
        Assert.Equal("PH", week.GetProperty("person").GetProperty("country").GetString());

        var bad = await admin.PutAsJsonAsync($"/api/people/{abby}/time-zone", new { timeZone = "Manila" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var notAdmin = await abbyClient.PutAsJsonAsync($"/api/people/{abby}/time-zone", new { timeZone = "Europe/Malta" }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.StatusCode);
    }

    [Fact]
    public async Task The_admin_adds_a_day_the_list_doesnt_have_and_only_such_a_day_can_be_removed()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (_, sam) = await factory.MemberAsync("sam.holidays@example.com");
        await Page(admin);

        var added = await admin.PostAsJsonAsync("/api/admin/holidays", new { country = "MT", date = "2026-12-24", name = "Christmas Eve" }, Ct);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var day = await added.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(day.GetProperty("manual").GetBoolean());
        Assert.Contains("Christmas Eve", await HolidaysOf(sam));

        var again = await admin.PostAsJsonAsync("/api/admin/holidays", new { country = "MT", date = "2026-12-24", name = "Again" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        var fetched = Day(Country(await Page(admin), "MT"), "2026-12-25").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/admin/holidays/{fetched}", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/holidays/{day.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        Assert.DoesNotContain("Christmas Eve", await HolidaysOf(sam));
    }

    [Fact]
    public async Task A_person_can_say_they_work_on_a_holiday()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (client, kai) = await factory.MemberAsync("kai.holidays@example.com");
        await Page(admin);

        var id = await factory.AsOrgAsync((db, _) => db.CalendarEvents.Where(e => e.UserId == kai && e.Title == "Christmas Day").Select(e => e.Id).SingleAsync(Ct));
        (await client.PutAsJsonAsync($"/api/calendar-events/{id}/blocks", new { blocks = false }, Ct)).EnsureSuccessStatusCode();
        Assert.DoesNotContain("Christmas Day", await HolidaysOf(kai));

        // Their answer survives the next pass.
        await factory.Services.GetRequiredService<HolidayJob>().RunOnceAsync(Ct);
        Assert.DoesNotContain("Christmas Day", await HolidaysOf(kai));
    }

    [Fact]
    public async Task Without_the_source_the_page_still_opens_and_only_an_admin_can_use_it()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (member, _) = await factory.MemberAsync("noor.holidays@example.com");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/admin/holidays", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/admin/holidays", new { country = "MT", date = "2026-12-24", name = "x" }, Ct)).StatusCode);

        factory.Holidays.Down = true;
        try
        {
            var page = await admin.GetAsync("/api/admin/holidays?year=2027", Ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }
        finally
        {
            factory.Holidays.Down = false;
        }
    }

    [Fact]
    public async Task The_page_opens_on_the_next_60_days_and_a_year_on_request()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        await factory.MemberAsync("ruth.holidays@example.com");

        // 3 December 2026 to 31 January 2027: across the new year, nothing after.
        var ahead = await Page(admin);
        Assert.Equal(JsonValueKind.Null, ahead.GetProperty("year").ValueKind);
        Assert.Equal(("2026-12-03", "2027-01-31"), (ahead.GetProperty("from").GetString(), ahead.GetProperty("to").GetString()));
        var dates = Country(ahead, "MT").GetProperty("holidays").EnumerateArray().Select(h => h.GetProperty("date").GetString()).ToList();
        Assert.Contains("2027-01-01", dates);
        Assert.DoesNotContain("2027-03-19", dates);
        Assert.Equal("date.nager.at", Country(ahead, "MT").GetProperty("source").GetString());

        var year = await admin.GetFromJsonAsync<JsonElement>("/api/admin/holidays?year=2027", Ct);
        Assert.Equal(2027, year.GetProperty("year").GetInt32());
        Assert.Contains(Country(year, "MT").GetProperty("holidays").EnumerateArray(), h => h.GetProperty("date").GetString() == "2027-03-19");
    }

    [Fact]
    public async Task On_the_Person_page_Keptʼs_holiday_wins_over_their_calendar()
    {
        Lists();
        var admin = await factory.ManagerAsync();
        var (_, lea) = await factory.MemberAsync("lea.holidays@example.com");
        await Page(admin);

        // Lea's own out-of-office from 24 to 26 December (Malta time) covers Christmas too.
        await factory.AsOrgAsync((db, org) =>
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Malta");
            var at = (int day) => new DateTimeOffset(new DateTime(2026, 12, day), zone.GetUtcOffset(new DateTime(2026, 12, day))).ToUniversalTime();
            var e = new CalendarEvent { OrgId = org, UserId = lea, Title = "Away", Start = at(24), End = at(27), AllDay = true, OutOfOffice = true };
            e.Classify();
            db.CalendarEvents.Add(e);
            return Task.CompletedTask;
        });

        var off = await admin.GetFromJsonAsync<JsonElement>($"/api/people/{lea}/time-off", Ct);
        var around = off.GetProperty("periods").EnumerateArray()
            .Where(p => string.CompareOrdinal(p.GetProperty("from").GetString(), "2026-12-24") >= 0 && string.CompareOrdinal(p.GetProperty("to").GetString(), "2026-12-26") <= 0)
            .Select(p => (p.GetProperty("from").GetString(), p.GetProperty("source").GetString(), p.GetProperty("name").GetString(), p.GetProperty("country").GetString()))
            .ToList();
        Assert.Equal([("2026-12-24", "calendar", null, null), ("2026-12-25", "publicHoliday", "Christmas Day", "MT"), ("2026-12-26", "calendar", null, null)], around);
    }

    [Fact]
    public void Israels_days_off_are_the_rest_days_and_Independence_Day_with_their_eves_unticked()
    {
        HebcalHolidaySource.HebcalItem Item(string date, string title, bool? yomtov = null, string? hebrew = null) => new(title, date, "holiday", yomtov, hebrew);
        var days = HebcalHolidaySource.Parse(
        [
            Item("2026-03-03", "Purim"),
            Item("2026-04-01", "Erev Pesach", hebrew: "ערב פסח"),
            Item("2026-04-02", "Pesach I", true, "פסח א׳"),
            Item("2026-04-03", "Pesach II (CH''M)"),
            Item("2026-04-22", "Yom HaAtzma’ut", hebrew: "יום העצמאות"),
            Item("2026-07-22", "Erev Tish’a B’Av"),
            Item("2026-09-12", "Rosh Hashana 5787", true, "ראש השנה תשפ״ז"),
        ]);

        Assert.Equal(
            [("2026-04-01", "Erev Pesach", false), ("2026-04-02", "Pesach I", true), ("2026-04-22", "Yom HaAtzma’ut", true), ("2026-09-12", "Rosh Hashana", true)],
            days.Select(d => (d.Date.ToString("yyyy-MM-dd"), d.Name, d.Public)).ToList());
        Assert.Equal("ראש השנה", days.Last().LocalName);
    }
}
