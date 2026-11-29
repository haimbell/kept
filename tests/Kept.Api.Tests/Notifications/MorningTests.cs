using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Notifications;
using Kept.Core.Calendar;
using Kept.Core.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Notifications;

/// <summary>The morning message: once per person and working day, at their own start of day, only what changed.</summary>
public sealed class MorningTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PushHost _host = PushHost.For(factory);

    /// <summary>Local time in a zone, December 2026: Thursday the 3rd, Friday the 4th, Sunday the 6th, Monday the 7th.</summary>
    private static DateTimeOffset At(string zone, int day, string hhmm)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        var local = new DateTime(2026, 12, day).Add(TimeSpan.Parse(hhmm));
        return new DateTimeOffset(local, tz.GetUtcOffset(local)).ToUniversalTime();
    }

    private static readonly DayOfWeek[] SundayToThursday = [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday];
    private static readonly DayOfWeek[] MondayToFriday = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    /// <summary>A member who set their week, zone and language the way the app does (the setup wizard's week step).</summary>
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string email, string zone, DayOfWeek[] days, string language = "en")
    {
        var (client, id) = await _host.MemberAsync(email);
        var week = new { days = days.Select(d => d.ToString().ToLowerInvariant()), start = "09:00", end = "17:00", timeZone = zone, language, recurring = Array.Empty<object>() };
        (await client.PutAsJsonAsync("/api/setup/week", week, Ct)).EnsureSuccessStatusCode();
        return (client, id);
    }

    private Task MorningTickAsync() => _host.AsOrgAsync((sp, _) => sp.GetRequiredService<MorningService>().TickAsync(Ct));

    private async Task<List<MorningMessage>> MessagesAsync(Guid userId)
    {
        var list = new List<MorningMessage>();
        await _host.AsOrgAsync(async (_, db) => list = await db.MorningMessages.AsNoTracking().Where(m => m.UserId == userId).OrderBy(m => m.Date).ToListAsync(Ct));
        return list;
    }

    private Task MeetingAsync(Guid userId, string title, DateTimeOffset start, int minutes = 30) => _host.AsOrgAsync(async (_, db) =>
    {
        db.CalendarEvents.Add(new CalendarEvent { UserId = userId, Title = title, Start = start, End = start.AddMinutes(minutes), Kind = CalendarEventKind.Meeting });
        await Task.CompletedTask;
    });

    [Fact]
    public async Task A_sunday_to_thursday_person_gets_one_message_at_the_start_of_their_day()
    {
        const string zone = "Asia/Jerusalem";
        factory.Clock.Set(At(zone, 4, "08:00"));
        var (yael, id) = await PersonAsync("yael.morning@example.com", zone, SundayToThursday, language: "he");
        var endpoint = await PushHost.DeviceAsync(yael, "yael");

        // Friday and Saturday are her weekend; Sunday before nine is not her day yet.
        foreach (var (day, time) in new[] { (4, "09:30"), (5, "10:00"), (6, "08:59") })
        {
            factory.Clock.Set(At(zone, day, time));
            await MorningTickAsync();
        }

        Assert.Empty(await MessagesAsync(id));

        factory.Clock.Set(At(zone, 6, "09:00"));
        await MorningTickAsync();
        factory.Clock.Set(At(zone, 6, "09:05"));
        await MorningTickAsync();
        var message = Assert.Single(await MessagesAsync(id));
        Assert.Equal(new DateOnly(2026, 12, 6), message.Date);
        Assert.Equal("בוקר טוב — עוד אין כלום בתוכנית להיום.", message.Text);
        Assert.False(message.Changed);

        // One push, sent once.
        await _host.TickAsync();
        await _host.TickAsync();
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("בוקר טוב", push.Title);
        Assert.Equal("עוד אין כלום בתוכנית להיום.", push.Body);
        Assert.Equal("/today", push.Url);

        // Shown on Today until dismissed.
        var shown = await (await yael.GetAsync("/api/morning", Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(message.Text, shown.GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await yael.PostAsync($"/api/morning/{message.Id}/dismiss", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await yael.GetAsync("/api/morning", Ct)).StatusCode);
    }

    [Fact]
    public async Task Each_person_gets_it_when_their_own_day_starts()
    {
        var (_, ben) = await PersonAsync("ben.morning@example.com", "Asia/Jerusalem", MondayToFriday);
        var (_, ana) = await PersonAsync("ana.morning@example.com", "America/New_York", MondayToFriday);

        // Monday 07:00 UTC: 09:00 in Jerusalem, 02:00 in New York.
        factory.Clock.Set(new DateTimeOffset(2026, 12, 7, 7, 0, 0, TimeSpan.Zero));
        await MorningTickAsync();
        Assert.Equal(new DateOnly(2026, 12, 7), Assert.Single(await MessagesAsync(ben)).Date);
        Assert.Empty(await MessagesAsync(ana));

        // 14:00 UTC: 09:00 in New York.
        factory.Clock.Set(new DateTimeOffset(2026, 12, 7, 14, 0, 0, TimeSpan.Zero));
        await MorningTickAsync();
        Assert.Equal(new DateOnly(2026, 12, 7), Assert.Single(await MessagesAsync(ana)).Date);
        Assert.Single(await MessagesAsync(ben));
    }

    [Fact]
    public async Task Nothing_changed_names_the_first_block_and_changes_are_all_it_says()
    {
        const string zone = "Asia/Jerusalem";
        factory.Clock.Set(At(zone, 3, "16:00"));
        var (omri, id) = await PersonAsync("omri.morning@example.com", zone, MondayToFriday);
        await MeetingAsync(id, "Acme renewal prep", At(zone, 4, "09:30"));
        await MeetingAsync(id, "Globex call", At(zone, 4, "11:00"));

        // Thursday afternoon he looks at his week: that is what he last saw.
        (await omri.GetAsync("/api/week", Ct)).EnsureSuccessStatusCode();
        factory.Clock.Set(At(zone, 4, "09:00"));
        await MorningTickAsync();
        Assert.Equal("Good morning — your first block is at 09:30 (Acme renewal prep).", Assert.Single(await MessagesAsync(id)).Text);

        // Friday afternoon he opens Today with Monday's meetings in it; over the weekend they change.
        await MeetingAsync(id, "Weekly planning", At(zone, 7, "10:00"));
        await MeetingAsync(id, "Acme renewal", At(zone, 7, "11:00"));
        await MeetingAsync(id, "Board prep", At(zone, 7, "15:00"));
        factory.Clock.Set(At(zone, 4, "16:00"));
        (await omri.GetAsync("/api/day", Ct)).EnsureSuccessStatusCode();
        await _host.AsOrgAsync(async (_, db) =>
        {
            var acme = await db.CalendarEvents.SingleAsync(e => e.UserId == id && e.Title == "Acme renewal", Ct);
            acme.Start = At(zone, 7, "14:00");
            acme.End = At(zone, 7, "14:30");
            db.CalendarEvents.Remove(await db.CalendarEvents.SingleAsync(e => e.UserId == id && e.Title == "Board prep", Ct));
        });
        await MeetingAsync(id, "Globex reply", At(zone, 7, "16:00"));

        factory.Clock.Set(At(zone, 7, "09:00"));
        await MorningTickAsync();
        var monday = (await MessagesAsync(id)).Last();
        Assert.True(monday.Changed);
        Assert.Equal("Since Friday: Acme renewal moved to 14:00 · Globex reply at 16:00 · Board prep cancelled", monday.Text);
    }
}
