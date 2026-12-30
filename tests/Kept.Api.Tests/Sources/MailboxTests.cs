using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Google;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Sources;

/// <summary>Mailbox consent, Gmail and Calendar sync through a fake Google: nobody's mail is read without their own connection.</summary>
public sealed class MailboxTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private async Task<Guid> ConnectionIdAsync(Guid userId, string provider) =>
        await _host.AsOrgAsync(async (_, db) => await db.Connections.Where(c => c.UserId == userId && c.Provider == provider).Select(c => c.Id).SingleAsync(Ct));

    private async Task SyncAsync(HttpClient client, Guid connectionId)
    {
        var response = await client.PostAsync($"/api/connections/{connectionId}/sync", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await SourcesHost.Json(response)).GetProperty("error").ValueKind);
    }

    private async Task PoliciesAsync()
    {
        // The org exists whichever test runs first.
        await factory.ManagerAsync();
        await _host.AsOrgAsync(async (_, db) =>
        {
            if (await db.ResponsePolicies.AnyAsync(p => p.Name == "Client email · key accounts", Ct)) return;
            db.ClientTierRules.Add(new ClientTierRule { Pattern = "brightpath.example", Tier = "Key account" });
            db.ResponsePolicies.Add(new ResponsePolicy { Name = "Client email · key accounts", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, ClientTier = "Key account", Assignment = AssignmentStrategy.CrmOwner, TargetMinutes = 60, DeadlineMinutes = 240, TaskEffortSeconds = 1200, TaskMinBlockMinutes = 20 });
        });
    }

    [Fact]
    public async Task Connecting_a_mailbox_takes_the_persons_own_consent_in_their_own_browser()
    {
        factory.Clock.Set(L(3, "09:00"));
        var maya = await _host.MemberAsync("maya.consent@example.com");

        var noConsent = await maya.Client.PostAsJsonAsync("/api/connections/google/start", new { product = "gmail", consent = false }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.PostAsJsonAsync("/api/connections/google/start", new { product = "sharedInbox", consent = true }, Ct)).StatusCode);

        // Someone else's browser can't finish Maya's flow: it lacks the nonce cookie set when she started.
        var start = await SourcesHost.Json(await maya.Client.PostAsJsonAsync("/api/connections/google/start", new { product = "gmail", consent = true }, Ct));
        var state = FakeGoogle.StateOf(start.GetProperty("url").GetString()!);
        var stranger = await _host.AdminAsync();
        var hijack = await stranger.GetAsync($"/api/connections/google/callback?code=code:attacker@example.org&state={Uri.EscapeDataString(state)}", Ct);
        Assert.Equal("/settings/connections?google=invalid", hijack.Headers.Location?.ToString());
        Assert.Equal("/settings/connections?google=invalid", (await maya.Client.GetAsync("/api/connections/google/callback?code=code:x@example.org&state=forged", Ct)).Headers.Location?.ToString());

        // Unticking the Gmail permission on Google's screen stores nothing.
        _host.Google.DeclinedScopes.Add("declined@example.com");
        Assert.Equal("/settings/connections?google=scope", (await _host.ConnectGoogleAsync(maya.Client, "gmail", "declined@example.com")).Headers.Location?.ToString());

        var done = await _host.ConnectGoogleAsync(maya.Client, "gmail", "maya.consent@example.com");
        Assert.Equal("/settings/connections?connected=gmail", done.Headers.Location?.ToString());

        await _host.AsOrgAsync(async (_, db) =>
        {
            var connection = await db.Connections.SingleAsync(c => c.Provider == "gmail" && c.UserId == maya.Id, Ct);
            Assert.Equal((ConnectionScope.User, (Guid?)maya.Id, "maya.consent@example.com"), (connection.Scope, connection.UserId, connection.DisplayName));
            Assert.DoesNotContain("rt-maya", connection.CredentialsCiphertext);
            Assert.True(await db.JobLeases.AnyAsync(j => j.ConnectionId == connection.Id, Ct));
        });

        var mine = await maya.Client.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        Assert.Equal("gmail", Assert.Single(mine.GetProperty("mine").EnumerateArray()).GetProperty("provider").GetString());
        Assert.True(mine.GetProperty("googleConfigured").GetBoolean());

        // Only Maya can disconnect it; the admin can't.
        var id = await ConnectionIdAsync(maya.Id, "gmail");
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.DeleteAsync($"/api/connections/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsync($"/api/connections/{id}/sync", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Only_a_connected_mailbox_is_read_and_only_client_threads_raise_tasks()
    {
        factory.Clock.Set(L(3, "11:00"));
        await PoliciesAsync();
        var maya = await _host.MemberAsync("maya.mail@example.com");
        var tom = await _host.MemberAsync("tom.mail@example.com");
        const string mayaBox = "maya.mail@example.com";
        _host.Google.AddMessage(mayaBox, "t-adele", "Adèle Martin <adele@brightpath.example>", mayaBox, L(3, "10:30"), "Renewal paperwork", "<adele-1@brightpath.example>");
        _host.Google.AddMessage(mayaBox, "t-friend", "Sam <friend@gmail.com>", mayaBox, L(3, "10:40"), "Dinner?");
        _host.Google.AddMessage(mayaBox, "t-news", "Brightpath <noreply@brightpath.example>", mayaBox, L(3, "10:45"), "Newsletter");
        _host.Google.AddMessage("tom.mail@example.com", "t-tom", "adele@brightpath.example", "tom.mail@example.com", L(3, "10:00"));

        await _host.ConnectGoogleAsync(maya.Client, "gmail", mayaBox);
        var connection = await ConnectionIdAsync(maya.Id, "gmail");
        await SyncAsync(maya.Client, connection);

        // The search asked Google for client senders only; personal mail was never fetched, Tom's mailbox never touched.
        Assert.All(_host.Google.Queries, q => Assert.Contains("brightpath.example", q));
        Assert.DoesNotContain(_host.Google.Reads, r => r.Contains("t-friend"));
        Assert.DoesNotContain(_host.Google.TokensUsed, t => t.Contains("tom.mail"));

        var trigger = await _host.AsOrgAsync(async (_, db) => await db.TriggerEvents.SingleAsync(e => e.ExternalId == "<adele-1@brightpath.example>", Ct));
        Assert.Equal((L(3, "10:30"), "Key account"), (trigger.OccurredAt, trigger.ClientTier));
        var task = await _host.AsOrgAsync(async (_, db) => await db.WorkItems.SingleAsync(w => w.TriggerEventId == trigger.Id, Ct));
        // No CRM owner: the recipient. The clock started when Adèle wrote, not when Kept noticed.
        Assert.Equal((maya.Id, "Reply to Adèle · Brightpath", L(3, "11:30")), (task.OwnerId, task.Title, task.TargetAt));
        Assert.Equal(1, await _host.AsOrgAsync(async (_, db) => await db.TriggerEvents.CountAsync(Ct)));

        // Maya sees the thread she was asked about; her manager sees only that she connected.
        var threads = await maya.Client.GetFromJsonAsync<JsonElement>("/api/mailbox/threads", Ct);
        var thread = Assert.Single(threads.EnumerateArray());
        Assert.Equal(("Renewal paperwork", true), (thread.GetProperty("subject").GetString(), thread.GetProperty("external").GetBoolean()));
        var admin = await _host.AdminAsync();
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/mailbox/threads", Ct)).EnumerateArray());
        var people = (await admin.GetFromJsonAsync<JsonElement>("/api/connections", Ct)).GetProperty("people").EnumerateArray().ToList();
        Assert.True(people.Single(p => p.GetProperty("userId").GetGuid() == maya.Id).GetProperty("mailbox").GetBoolean());
        Assert.False(people.Single(p => p.GetProperty("userId").GetGuid() == tom.Id).GetProperty("mailbox").GetBoolean());
        Assert.DoesNotContain("Renewal", (await admin.GetStringAsync("/api/connections", Ct)));

        // A second sync doesn't raise it twice.
        await SyncAsync(maya.Client, connection);
        Assert.Equal(1, await _host.AsOrgAsync(async (_, db) => await db.TriggerEvents.CountAsync(Ct)));

        // Maya replies: Kept suggests done, she confirms, and the response time is kept.
        factory.Clock.Set(L(3, "11:20"));
        _host.Google.AddMessage(mayaBox, "t-adele", mayaBox, "adele@brightpath.example", L(3, "11:10"), "Re: Renewal paperwork");
        await SyncAsync(maya.Client, connection);
        var suggestion = Assert.Single((await maya.Client.GetFromJsonAsync<JsonElement>("/api/triggers/suggestions", Ct)).EnumerateArray());
        Assert.Equal(task.Id, suggestion.GetProperty("taskId").GetGuid());
        Assert.Equal(WorkStatus.Open, (await _host.AsOrgAsync(async (_, db) => await db.WorkItems.SingleAsync(w => w.Id == task.Id, Ct))).Status);

        Assert.Equal(HttpStatusCode.Forbidden, (await tom.Client.PostAsync($"/api/triggers/{trigger.Id}/done", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await maya.Client.PostAsync($"/api/triggers/{trigger.Id}/done", null, Ct)).StatusCode);
        await _host.AsOrgAsync(async (_, db) =>
        {
            var resolved = await db.TriggerEvents.SingleAsync(e => e.Id == trigger.Id, Ct);
            Assert.Equal((L(3, "11:10"), (int?)40 * 60), (resolved.ResolvedAt, resolved.ResponseSeconds));
            Assert.Equal(WorkStatus.Done, (await db.WorkItems.SingleAsync(w => w.Id == task.Id, Ct)).Status);
        });
        Assert.Empty((await maya.Client.GetFromJsonAsync<JsonElement>("/api/triggers/suggestions", Ct)).EnumerateArray());
    }

    [Fact]
    public async Task Calendar_sync_classifies_client_meetings_and_leave_and_keeps_its_cursor()
    {
        factory.Clock.Set(L(3, "08:00"));
        await PoliciesAsync();
        var noa = await _host.MemberAsync("noa.cal@example.com");
        const string box = "noa.cal@example.com";
        _host.Google.Events[box] =
        [
            new GoogleEvent("e-client", "confirmed", "Call · Brightpath", L(3, "13:00"), L(3, "14:00"), null, null, "default", null,
                [new GoogleAttendee(box, true, false), new GoogleAttendee("adele@brightpath.example", false, false)], "https://calendar.example/e-client"),
            new GoogleEvent("e-team", "confirmed", "Team standup", L(3, "09:00"), L(3, "09:30"), null, null, "default", null,
                [new GoogleAttendee(box, true, false), new GoogleAttendee("dana@example.com", false, false), new GoogleAttendee("room-1@resource.example", false, true)], null),
            new GoogleEvent("e-ooo", "confirmed", "Out of office", L(4, "13:00"), L(4, "17:00"), null, null, "outOfOffice", null, [], null),
            new GoogleEvent("e-free", "confirmed", "Maybe gym", L(3, "18:00"), L(3, "19:00"), null, null, "default", "transparent", [], null),
            new GoogleEvent("e-holiday", "confirmed", "Holiday", null, null, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 9), "default", null, [], null),
            new GoogleEvent("e-away", "confirmed", "Away", null, null, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11), "outOfOffice", null, [], null),
        ];

        Assert.Equal("/settings/connections?connected=calendar", (await _host.ConnectGoogleAsync(noa.Client, "calendar", box)).Headers.Location?.ToString());
        var connection = await ConnectionIdAsync(noa.Id, "google-calendar");
        await SyncAsync(noa.Client, connection);

        var events = await _host.AsOrgAsync(async (_, db) => await db.CalendarEvents.Where(e => e.ConnectionId == connection).ToDictionaryAsync(e => e.ExternalId!, Ct));
        Assert.Equal(["e-away", "e-client", "e-holiday", "e-ooo", "e-team"], events.Keys.Order());
        Assert.Equal((MeetingAudience.Client, Lateness.BeOnTime, true), (events["e-client"].Audience, events["e-client"].Lateness, events["e-client"].Fixed));
        Assert.Equal((MeetingAudience.Internal, Lateness.LateIsOk), (events["e-team"].Audience, events["e-team"].Lateness));
        Assert.Equal(CalendarEventKind.Leave, events["e-ooo"].Kind);
        // Only out of office blocks: an all-day event that isn't is a note, shown but planned through.
        Assert.Equal((CalendarEventKind.Note, L(8, "00:00"), L(9, "00:00")), (events["e-holiday"].Kind, events["e-holiday"].Start, events["e-holiday"].End));
        Assert.Equal(CalendarEventKind.Leave, events["e-away"].Kind);

        // The plan sees the client call; the next sync uses the stored sync token and applies only the changes.
        var day = await noa.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-03", Ct);
        Assert.Contains(day.GetProperty("events").EnumerateArray(), e => e.GetProperty("lateness").GetString() == "beOnTime");
        Assert.Equal("sync-noa.cal@example.com-1", await _host.AsOrgAsync(async (_, db) => (await db.Connections.SingleAsync(c => c.Id == connection, Ct)).SyncCursor));
        _host.Google.Changes[box] = [new GoogleEvent("e-team", "cancelled", null, null, null, null, null, null, null, [], null)];
        await SyncAsync(noa.Client, connection);
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.False(await db.CalendarEvents.AnyAsync(e => e.ExternalId == "e-team" && e.ConnectionId == connection, Ct));
            Assert.True(await db.CalendarEvents.AnyAsync(e => e.ExternalId == "e-client" && e.ConnectionId == connection, Ct));
            Assert.Equal("sync-noa.cal@example.com-2", (await db.Connections.SingleAsync(c => c.Id == connection, Ct)).SyncCursor);
        });
    }

    [Fact]
    public async Task A_person_says_whether_an_all_day_event_blocks_and_sync_keeps_it()
    {
        factory.Clock.Set(L(3, "08:00"));
        var noa = await _host.MemberAsync("noa.allday@example.com");
        const string box = "noa.allday.cal@example.com";
        _host.Google.Events[box] = [new GoogleEvent("e-bday", "confirmed", "Dana's birthday", null, null, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 9), "default", null, [], null)];
        await _host.ConnectGoogleAsync(noa.Client, "calendar", box);
        var connection = await ConnectionIdAsync(noa.Id, "google-calendar");
        await SyncAsync(noa.Client, connection);
        var id = await _host.AsOrgAsync(async (_, db) => await db.CalendarEvents.Where(e => e.ConnectionId == connection).Select(e => e.Id).SingleAsync(Ct));

        async Task<(string Kind, JsonElement Override)> DayAsync()
        {
            var day = await noa.Client.GetFromJsonAsync<JsonElement>("/api/day?date=2026-12-08", Ct);
            var e = day.GetProperty("events").EnumerateArray().Single();
            return (e.GetProperty("kind").GetString()!, e.GetProperty("blocksOverride"));
        }

        var shown = await DayAsync();
        Assert.Equal(("note", JsonValueKind.Null), (shown.Kind, shown.Override.ValueKind));

        Assert.Equal(HttpStatusCode.NoContent, (await noa.Client.PutAsJsonAsync($"/api/calendar-events/{id}/blocks", new { blocks = true }, Ct)).StatusCode);
        var blocked = await DayAsync();
        Assert.Equal(("leave", true), (blocked.Kind, blocked.Override.GetBoolean()));

        // The calendar changes the event; the person's say stays.
        _host.Google.Changes[box] = [new GoogleEvent("e-bday", "confirmed", "Dana's birthday party", null, null, new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 9), "default", null, [], null)];
        await SyncAsync(noa.Client, connection);
        Assert.Equal("leave", (await DayAsync()).Kind);

        Assert.Equal(HttpStatusCode.NoContent, (await noa.Client.PutAsJsonAsync($"/api/calendar-events/{id}/blocks", new { blocks = (bool?)null }, Ct)).StatusCode);
        Assert.Equal("note", (await DayAsync()).Kind);

        // Someone else's event isn't theirs to change.
        var other = await _host.MemberAsync("ido.allday@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/calendar-events/{id}/blocks", new { blocks = true }, Ct)).StatusCode);
    }
}
