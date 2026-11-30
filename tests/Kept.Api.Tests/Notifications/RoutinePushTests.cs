using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Notifications;
using Kept.Api.Routines;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Notifications;

/// <summary>
/// A routine someone gives you: one push, with Accept (a single-use token, the manager's estimate) and Open; none for
/// a routine you set up yourself; quiet hours; the token refused once used, declined or stopped; Hebrew.
/// </summary>
public sealed class RoutinePushTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Malta local time in December 2026 (UTC+1). Thursday is the 3rd, Friday the 4th, Monday the 7th.</summary>
    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly PushHost _host = PushHost.For(factory);

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private async Task<Guid> DanaAsync()
    {
        await factory.ManagerAsync();
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) => id = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        return id;
    }

    /// <summary>A routine set up for <paramref name="owner"/> by <paramref name="by"/>: waiting to be accepted when that is someone else.</summary>
    private async Task<Guid> RoutineAsync(Guid owner, Guid by, string title, DateTimeOffset at, Cadence cadence = Cadence.Monthly, int? dayOfMonth = 3,
        DayOfWeek? weekday = null, int effortMinutes = 180)
    {
        var id = Guid.Empty;
        await _host.AsOrgAsync(async (_, db) =>
        {
            var self = owner == by;
            var routine = new Routine
            {
                OwnerId = owner, CreatedById = by, Title = title, Cadence = cadence, DayOfMonth = cadence == Cadence.Monthly ? dayOfMonth : null,
                Weekday = cadence == Cadence.Weekly ? weekday : null, LeadDays = 3, EffortMinutes = effortMinutes,
                State = self ? RoutineState.Active : RoutineState.Proposed, AcceptedAt = self ? at : null, CreatedAt = at, UpdatedAt = at,
            };
            db.Routines.Add(routine);
            id = routine.Id;
            await Task.CompletedTask;
        });
        return id;
    }

    private async Task<Routine> StoredAsync(Guid id)
    {
        Routine? routine = null;
        await _host.AsOrgAsync(async (_, db) => routine = await db.Routines.AsNoTracking().SingleAsync(r => r.Id == id, Ct));
        return routine!;
    }

    private async Task<List<Notification>> NotificationsAsync(Guid routine)
    {
        var list = new List<Notification>();
        await _host.AsOrgAsync(async (_, db) => list = await db.Notifications.AsNoTracking().Where(n => n.Key == $"routine:{routine}").ToListAsync(Ct));
        return list;
    }

    private async Task TickAtAsync(DateTimeOffset at)
    {
        factory.Clock.Set(at);
        await _host.TickAsync();
    }

    [Fact]
    public async Task A_routine_someone_gave_you_is_pushed_once_and_its_Accept_works_once()
    {
        // Push is on from before the routine is given (only what appears after that is pushed).
        factory.Clock.Set(L(3, "10:00"));
        var dana = await DanaAsync();
        var (ori, oriId) = await _host.MemberAsync("ori.routine@example.com");
        var endpoint = await PushHost.DeviceAsync(ori, "ori");

        var invoices = await RoutineAsync(oriId, dana, "Issue invoices to all clients", L(3, "10:00"));
        // One Ori set up for himself has nothing to accept, so no push.
        var own = await RoutineAsync(oriId, oriId, "Water the office plants", L(3, "10:00"), Cadence.Weekly, weekday: DayOfWeek.Friday, effortMinutes: 15);
        await TickAtAsync(L(3, "10:01"));
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Needs you · Issue invoices to all clients", push.Title);
        Assert.Equal("Dana Levi gave you a routine: monthly by the 3rd · 3 h", push.Body);
        Assert.Equal($"/today?attention=r:{invoices}&from=push", push.Url);
        Assert.Equal($"kept-routine:{invoices}", push.Tag);
        Assert.Equal(RoutinesModule.AnswerPath, push.AnswerPath);
        Assert.Equal(["accept", "open"], push.Actions!.Select(a => a.Action));
        Assert.Equal("Accept", push.Actions![0].Title);
        Assert.Equal($"/today?attention=r:{invoices}&from=push", push.Actions![1].Open);
        Assert.NotNull(push.Token);
        Assert.Contains("\"answerPath\":\"/api/routines/answer\"", WebPushSender.Serialize(push));
        Assert.Empty(await NotificationsAsync(own));

        // Once per routine, however often the job runs.
        await TickAtAsync(L(3, "10:05"));
        await TickAtAsync(L(3, "11:30"));
        Assert.Single(_host.Push.To(endpoint));
        Assert.Single(await NotificationsAsync(invoices));

        // Someone else signed in can't use Ori's token; the push itself (no session) can, with "accept" only.
        var (other, _) = await _host.MemberAsync("not.ori.routine@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct)).StatusCode);
        var anonymous = _host.App.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = push.Token, action = "decline" }, Ct)).StatusCode);
        var answered = await anonymous.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        var body = await Json(answered);
        Assert.Equal("✓ Routine accepted", body.GetProperty("text").GetString());
        Assert.Equal($"/today?attention=r:{invoices}", body.GetProperty("url").GetString());

        // Accepted with Dana's estimate: running, no estimate of Ori's own, off his Needs attention.
        var stored = await StoredAsync(invoices);
        Assert.Equal(RoutineState.Active, stored.State);
        Assert.Null(stored.OwnerEffortMinutes);
        Assert.Equal(L(3, "11:30"), stored.AcceptedAt);
        Assert.Equal(0, (await Json(await ori.GetAsync("/api/attention/count", Ct))).GetProperty("toAccept").GetInt32());

        // Twice is refused; so is a token nobody was given.
        var again = await anonymous.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct);
        Assert.Equal(HttpStatusCode.Gone, again.StatusCode);
        Assert.Equal("Already answered.", (await Json(again)).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = new string('x', 43), action = "accept" }, Ct)).StatusCode);

        // A task's answer endpoint doesn't know a routine's token.
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsJsonAsync(Kept.Api.Acceptance.AcceptanceModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Waits_for_working_hours_and_its_Accept_stops_working_once_declined_or_stopped()
    {
        factory.Clock.Set(L(4, "17:30"));
        var dana = await DanaAsync();
        var admin = await factory.ManagerAsync();
        var (lea, leaId) = await _host.MemberAsync("lea.routine@example.com");
        var endpoint = await PushHost.DeviceAsync(lea, "lea");

        // Given on Friday evening: nothing over the weekend, the push on Monday morning.
        var report = await RoutineAsync(leaId, dana, "Send the pipeline report", L(4, "18:30"), Cadence.Weekly, weekday: DayOfWeek.Friday, effortMinutes: 90);
        // Given too, and stopped before Monday: never sent.
        var stopped = await RoutineAsync(leaId, dana, "Archive old tickets", L(4, "18:40"), Cadence.Weekly, weekday: DayOfWeek.Thursday, effortMinutes: 30);
        await TickAtAsync(L(4, "18:45"));
        await TickAtAsync(L(5, "11:00"));
        Assert.Empty(_host.Push.To(endpoint));
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/routines/{stopped}", Ct)).StatusCode);

        await TickAtAsync(L(7, "09:01"));
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Needs you · Send the pipeline report", push.Title);
        Assert.Equal("Dana Levi gave you a routine: weekly by Friday · 1 h 30 min", push.Body);
        Assert.Equal(NotificationOutcome.Stale, Assert.Single(await NotificationsAsync(stopped)).Outcome);

        // Declined in Kept: the push's Accept no longer works.
        Assert.Equal(HttpStatusCode.NoContent, (await lea.PostAsync($"/api/routines/{report}/decline", null, Ct)).StatusCode);
        var anonymous = _host.App.CreateClient();
        var declined = await anonymous.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct);
        Assert.Equal(HttpStatusCode.Gone, declined.StatusCode);
        Assert.Equal("No longer needed.", (await Json(declined)).GetProperty("text").GetString());
        Assert.Equal(RoutineState.Declined, (await StoredAsync(report)).State);

        // Another, delivered, then stopped by the manager: its Accept is refused too.
        var standup = await RoutineAsync(leaId, dana, "Write the weekly standup notes", L(7, "09:10"), Cadence.Weekly, weekday: DayOfWeek.Monday, effortMinutes: 20);
        await TickAtAsync(L(7, "09:11"));
        var second = _host.Push.To(endpoint)[^1];
        Assert.Equal("Needs you · Write the weekly standup notes", second.Title);
        Assert.Equal(HttpStatusCode.OK, (await admin.DeleteAsync($"/api/routines/{standup}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await anonymous.PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = second.Token, action = "accept" }, Ct)).StatusCode);
        Assert.Equal(RoutineState.Stopped, (await StoredAsync(standup)).State);
    }

    [Fact]
    public async Task In_Hebrew()
    {
        factory.Clock.Set(L(3, "10:00"));
        var dana = await DanaAsync();
        var (noa, noaId) = await _host.MemberAsync("noa.routine@example.com");
        await _host.AsOrgAsync((_, db) => db.Users.Where(u => u.Id == noaId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "he"), Ct));
        var endpoint = await PushHost.DeviceAsync(noa, "noa");

        await RoutineAsync(noaId, dana, "להוציא חשבוניות לכל הלקוחות", L(3, "10:00"), effortMinutes: 45);
        await TickAtAsync(L(3, "10:01"));
        var push = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("צריך אותך · להוציא חשבוניות לכל הלקוחות", push.Title);
        Assert.Equal("שגרה מאת Dana Levi: כל חודש עד ה-3 · 45 דק׳", push.Body);
        Assert.Equal(["לקבל", "לפתוח ב-Kept"], push.Actions!.Select(a => a.Title));

        var answered = await _host.App.CreateClient().PostAsJsonAsync(RoutinesModule.AnswerPath, new { token = push.Token, action = "accept" }, Ct);
        Assert.Equal("✓ השגרה התקבלה", (await Json(answered)).GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("en", Cadence.Monthly, 1, null, 60, "Dana gave you a routine: monthly by the 1st · 1 h")]
    [InlineData("en", Cadence.Monthly, 12, null, 5, "Dana gave you a routine: monthly by the 12th · 5 min")]
    [InlineData("en", Cadence.Monthly, 22, null, 150, "Dana gave you a routine: monthly by the 22nd · 2 h 30 min")]
    [InlineData("en", Cadence.Monthly, 31, null, 120, "Dana gave you a routine: monthly by the 31st · 2 h")]
    [InlineData("he", Cadence.Weekly, null, DayOfWeek.Sunday, 90, "שגרה מאת Dana: כל שבוע עד יום ראשון · 1 ש׳ 30 דק׳")]
    public void The_line_under_a_routines_title(string language, Cadence cadence, int? day, DayOfWeek? weekday, int minutes, string expected) =>
        Assert.Equal(expected, new NotificationText(language, TimeZoneInfo.Utc).RoutineLine("Dana", cadence, day, weekday, minutes));
}
