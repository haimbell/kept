using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kept.Api.Notifications;
using Kept.Api.Sources.Slack;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Notifications;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Notifications;

/// <summary>
/// Check-ins end to end, on a fake clock for a Sunday–Thursday person in Jerusalem: when each is asked, quiet hours,
/// one pending at a time, the single-use answer endpoint, the push buttons, and Slack DMs with verified button clicks.
/// </summary>
public sealed class CheckInTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Zone = "Asia/Jerusalem";

    private static readonly DayOfWeek[] SundayToThursday = [DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday];

    /// <summary>Jerusalem local time, December 2026 (UTC+2): Friday the 4th, Sunday the 6th, Monday the 7th.</summary>
    private static DateTimeOffset J(int day, string hhmm)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(Zone);
        var local = new DateTime(2026, 12, day).Add(TimeSpan.Parse(hhmm));
        return new DateTimeOffset(local, tz.GetUtcOffset(local)).ToUniversalTime();
    }

    private readonly CheckInHost _host = CheckInHost.For(factory);

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    private void At(int day, string hhmm) => factory.Clock.Set(J(day, hhmm));

    /// <summary>An open task of the person's with one block placed by hand (so replanning keeps it).</summary>
    private Task<Guid> TaskAsync(Guid userId, string title, DateTimeOffset start, int minutes, DateTimeOffset? deadline = null) => _host.AsOrgAsync(async (_, db) =>
    {
        var item = new WorkItem
        {
            Title = title, OwnerId = userId, CreatedById = userId, Status = WorkStatus.Open, EffortSeconds = minutes * 60, DeadlineAt = deadline,
            CreatedAt = start.AddDays(-1), UpdatedAt = start.AddDays(-1),
        };
        db.WorkItems.Add(item);
        db.ScheduledBlocks.Add(new ScheduledBlock { UserId = userId, WorkItemId = item.Id, Start = start, End = start.AddMinutes(minutes), Pinned = true, PlannedAt = start.AddDays(-1) });
        await Task.CompletedTask;
        return item.Id;
    });

    private Task<List<CheckIn>> CheckInsAsync(Guid userId) =>
        _host.AsOrgAsync((_, db) => db.CheckIns.AsNoTracking().Where(c => c.UserId == userId).OrderBy(c => c.CreatedAt).ToListAsync(Ct));

    private async Task<HttpResponseMessage> AnswerAsync(string token, string action, HttpClient? client = null) =>
        await (client ?? _host.Anonymous()).PostAsJsonAsync(CheckInsModule.AnswerPath, new { token, action }, Ct);

    private async Task<(HttpClient Client, Guid Id, string Endpoint)> PushPersonAsync(string key, string language = "en")
    {
        var (client, id) = await _host.PersonAsync($"{key}.checkin@example.com", Zone, SundayToThursday, language);
        return (client, id, await PushHost.DeviceAsync(client, key));
    }

    [Fact]
    public async Task Start_end_and_running_late_are_asked_at_their_moments_and_answered_once()
    {
        At(4, "08:00");
        var (_, id, endpoint) = await PushPersonAsync("yael");
        var acme = await TaskAsync(id, "Acme renewal prep", J(6, "10:00"), 60);
        var globex = await TaskAsync(id, "Globex reply", J(6, "11:00"), 30);
        // Friday is her weekend: a block then is never asked about.
        await TaskAsync(id, "Weekend thing", J(4, "10:00"), 30);
        At(4, "10:02");
        await _host.TickAsync();
        Assert.Empty(await CheckInsAsync(id));

        // Sunday: nothing before the block, then "starting now?" right after it starts, once.
        At(6, "09:59");
        await _host.TickAsync();
        Assert.Empty(_host.Push.To(endpoint));
        At(6, "10:01");
        await _host.TickAsync();
        At(6, "10:02");
        await _host.TickAsync();
        var start = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Acme renewal prep — starting now?", start.Title);
        Assert.Equal("Planned 10:00–11:00", start.Body);
        Assert.Equal("kept-checkin", start.Tag);
        Assert.Equal($"/today?task={acme}", start.Url);
        Assert.Equal(["start", "later15", "skip"], start.Actions!.Select(a => a.Action).ToArray());
        Assert.Equal(["Start", "In 15 min", "Skip today"], start.Actions!.Select(a => a.Title).ToArray());
        Assert.NotNull(start.Token);
        // Only the token's hash is kept.
        var saved = Assert.Single(await CheckInsAsync(id));
        Assert.Equal(CheckInService.Hash(start.Token!), saved.TokenHash);
        Assert.DoesNotContain(start.Token!, saved.TokenHash!, StringComparison.Ordinal);

        // Start: the clock runs from the answer, and the token is spent.
        At(6, "10:04");
        var started = await AnswerAsync(start.Token!, "start");
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("✓ Started 10:04", (await Json(started)).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.Gone, (await AnswerAsync(start.Token!, "start")).StatusCode);
        var entry = await _host.AsOrgAsync((_, db) => db.TimeEntries.AsNoTracking().SingleAsync(e => e.WorkItemId == acme, Ct));
        Assert.Equal(J(6, "10:04"), entry.Start);
        Assert.Null(entry.End);

        // Under way: nothing to ask.
        At(6, "10:30");
        await _host.TickAsync();
        Assert.Single(_host.Push.To(endpoint));

        // Just past the planned end, still running: "done?".
        At(6, "11:01");
        await _host.TickAsync();
        var end = _host.Push.To(endpoint)[^1];
        Assert.Equal("Done with Acme renewal prep?", end.Title);
        Assert.Equal(["done", "more30", "later"], end.Actions!.Select(a => a.Action).ToArray());

        // Still going five minutes later and Globex is due: running over. It replaces the "done?" (one pending at a time).
        At(6, "11:06");
        await _host.TickAsync();
        var late = _host.Push.To(endpoint)[^1];
        Assert.Equal("Running over — push Globex reply to 11:25?", late.Title);
        Assert.Equal("Acme renewal prep was planned until 11:00", late.Body);
        Assert.Equal(["push", "pick"], late.Actions!.Select(a => a.Action).ToArray());
        // "Pick another time" opens Globex in Kept instead of answering.
        Assert.Equal($"/today?task={globex}", late.Actions![1].Open);
        var all = await CheckInsAsync(id);
        Assert.Single(all, c => c.State == CheckInState.Pending);
        Assert.Equal(CheckInState.Superseded, all.Single(c => c.Kind == CheckInKind.End).State);
        Assert.Equal(HttpStatusCode.Gone, (await AnswerAsync(end.Token!, "done")).StatusCode);

        // Yes: Globex moves to 11:25, placed there.
        At(6, "11:07");
        var pushed = await AnswerAsync(late.Token!, "push");
        Assert.Equal("✓ Globex reply pushed to 11:25", (await Json(pushed)).GetProperty("text").GetString());
        var blocks = await _host.AsOrgAsync((_, db) => db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == globex && b.End > J(6, "11:07")).ToListAsync(Ct));
        var moved = Assert.Single(blocks);
        Assert.Equal(J(6, "11:25"), moved.Start);
        Assert.Equal(J(6, "11:55"), moved.End);
        Assert.True(moved.Pinned);

        // Nothing new to ask until Globex is due; the "done?" already asked isn't asked again.
        var count = _host.Push.To(endpoint).Count;
        At(6, "11:12");
        await _host.TickAsync();
        Assert.Equal(count, _host.Push.To(endpoint).Count);
    }

    [Fact]
    public async Task Started_the_day_after_its_block_it_is_asked_when_the_estimate_runs_out_once()
    {
        At(6, "08:00");
        var (client, id, endpoint) = await PushPersonAsync("gal");
        // Planned Sunday 11:00–11:20, never started then.
        var reply = await TaskAsync(id, "Reply on deal terms", J(6, "11:00"), 20);

        // Monday: started at 10:00, outside any block.
        At(7, "10:00");
        (await client.PostAsync($"/api/tasks/{reply}/start", null, Ct)).EnsureSuccessStatusCode();
        At(7, "10:19");
        await _host.TickAsync();
        Assert.Empty(_host.Push.To(endpoint));

        // Its 20 minutes ran out: "done?", with when it started and how long it was meant to take.
        At(7, "10:21");
        await _host.TickAsync();
        var end = Assert.Single(_host.Push.To(endpoint));
        Assert.Equal("Done with Reply on deal terms?", end.Title);
        Assert.Equal("Started 10:00 · estimated 20 min", end.Body);
        Assert.Equal(["done", "more30", "later"], end.Actions!.Select(a => a.Action).ToArray());

        // Unanswered and expired: not asked again for the same run.
        At(7, "12:00");
        await _host.TickAsync();
        At(7, "12:30");
        await _host.TickAsync();
        Assert.Single(_host.Push.To(endpoint));
    }

    [Fact]
    public async Task Quiet_hours_leave_and_the_switch_keep_check_ins_silent()
    {
        At(6, "08:00");
        var (client, id, endpoint) = await PushPersonAsync("omer");

        // After hours (17:00): no question.
        await TaskAsync(id, "Evening prep", J(6, "17:30"), 30);
        At(6, "17:32");
        await _host.TickAsync();

        // On leave: no question.
        await TaskAsync(id, "Leave day task", J(7, "10:00"), 30);
        await _host.AsOrgAsync(async (_, db) =>
        {
            db.CalendarEvents.Add(new CalendarEvent { UserId = id, Title = "Leave", Kind = CalendarEventKind.Leave, Start = J(7, "00:00"), End = J(8, "00:00"), AllDay = true });
            await Task.CompletedTask;
        });
        At(7, "10:02");
        await _host.TickAsync();

        // Check-ins off: no question either, while Act now and the rest stay as they were.
        (await client.PutAsJsonAsync("/api/notifications/settings", new { actNow = true, needsYou = true, morning = true, checkIns = false }, Ct)).EnsureSuccessStatusCode();
        var settings = (await Json(await client.GetAsync("/api/notifications", Ct))).GetProperty("settings");
        Assert.False(settings.GetProperty("checkIns").GetBoolean());
        Assert.Equal("push", settings.GetProperty("channel").GetString());
        await TaskAsync(id, "Tuesday task", J(8, "10:00"), 30);
        At(8, "10:02");
        await _host.TickAsync();

        Assert.Empty(await CheckInsAsync(id));
        Assert.Empty(_host.Push.To(endpoint));

        // Back on: the next block is asked about.
        (await client.PutAsJsonAsync("/api/notifications/settings", new { actNow = true, needsYou = true, morning = true, checkIns = true }, Ct)).EnsureSuccessStatusCode();
        await TaskAsync(id, "Tuesday later", J(8, "11:00"), 30);
        At(8, "11:01");
        await _host.TickAsync();
        Assert.Equal("Tuesday later — starting now?", Assert.Single(_host.Push.To(endpoint)).Title);
    }

    [Fact]
    public async Task Answers_run_the_task_panel_actions()
    {
        At(6, "08:00");
        var (_, id, endpoint) = await PushPersonAsync("lea", language: "he");

        // In 15 min: the block moves to 15 minutes from now, placed by hand.
        var report = await TaskAsync(id, "Board report", J(6, "10:00"), 45);
        At(6, "10:01");
        await _host.TickAsync();
        var asked = _host.Push.To(endpoint)[^1];
        Assert.Equal("Board report — מתחילים עכשיו?", asked.Title);
        Assert.Equal(["להתחיל", "בעוד 15 דק׳", "לדלג היום"], asked.Actions!.Select(a => a.Title).ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync(asked.Token!, "done")).StatusCode);
        var later = await Json(await AnswerAsync(asked.Token!, "later15"));
        Assert.Equal("✓ הוזז ל-10:16", later.GetProperty("text").GetString());
        var block = await _host.AsOrgAsync((_, db) => db.ScheduledBlocks.AsNoTracking().SingleAsync(b => b.WorkItemId == report && b.End > J(6, "10:01"), Ct));
        Assert.Equal(J(6, "10:16"), block.Start);
        Assert.Equal(45, (block.End - block.Start).TotalMinutes);

        // At the new start it asks again; this time Skip today: back in the plan from tomorrow.
        At(6, "10:17");
        await _host.TickAsync();
        var again = _host.Push.To(endpoint)[^1];
        Assert.Equal("Board report — מתחילים עכשיו?", again.Title);
        Assert.Equal("✓ דילגת היום", (await Json(await AnswerAsync(again.Token!, "skip"))).GetProperty("text").GetString());
        var item = await _host.AsOrgAsync((_, db) => db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == report, Ct));
        Assert.Equal(J(7, "00:00"), item.NotBefore);
        Assert.True(await _host.AsOrgAsync((_, db) => db.PlanEvents.AnyAsync(e => e.WorkItemId == report && e.Kind == PlanEventKind.NotDone, Ct)));

        // Need 30 more: the block runs on for 30 minutes from now.
        var deck = await TaskAsync(id, "Pitch deck", J(6, "12:00"), 30);
        At(6, "12:01");
        await _host.TickAsync();
        await AnswerAsync(_host.Push.To(endpoint)[^1].Token!, "start");
        At(6, "12:31");
        await _host.TickAsync();
        var done = _host.Push.To(endpoint)[^1];
        Assert.Equal("סיימת עם Pitch deck?", done.Title);
        Assert.Equal("✓ עוד 30 דקות, עד 13:01", (await Json(await AnswerAsync(done.Token!, "more30"))).GetProperty("text").GetString());
        var extended = await _host.AsOrgAsync((_, db) => db.ScheduledBlocks.AsNoTracking().Where(b => b.WorkItemId == deck && b.End > J(6, "12:31")).ToListAsync(Ct));
        Assert.Equal(J(6, "13:01"), Assert.Single(extended).End);

        // At the new end: Done, with the actual time recorded.
        At(6, "13:02");
        await _host.TickAsync();
        var finished = _host.Push.To(endpoint)[^1];
        Assert.Equal("סיימת עם Pitch deck?", finished.Title);
        Assert.Equal("✓ הסתיים ב-13:02", (await Json(await AnswerAsync(finished.Token!, "done"))).GetProperty("text").GetString());
        var closed = await _host.AsOrgAsync((_, db) => db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == deck, Ct));
        Assert.Equal(WorkStatus.Done, closed.Status);
        Assert.Equal(J(6, "13:02"), closed.CompletedAt);
        var entry = await _host.AsOrgAsync((_, db) => db.TimeEntries.AsNoTracking().SingleAsync(e => e.WorkItemId == deck, Ct));
        Assert.Equal((J(6, "12:01"), J(6, "13:02")), (entry.Start, entry.End!.Value));
    }

    [Fact]
    public async Task The_answer_endpoint_takes_only_a_live_token_of_its_own_person()
    {
        At(6, "08:00");
        var (noa, id, endpoint) = await PushPersonAsync("noa");
        var (stranger, _) = await _host.PersonAsync("stranger.checkin@example.com", Zone, SundayToThursday);
        await TaskAsync(id, "Quarterly review", J(6, "10:00"), 30);
        At(6, "10:01");
        await _host.TickAsync();
        var token = Assert.Single(_host.Push.To(endpoint)).Token!;

        Assert.Equal(HttpStatusCode.NotFound, (await AnswerAsync("not-a-real-token-but-long-enough", "start")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AnswerAsync("short", "start")).StatusCode);
        // Someone else signed in can't answer Noa's question, even holding its token.
        Assert.Equal(HttpStatusCode.Forbidden, (await AnswerAsync(token, "start", stranger)).StatusCode);
        Assert.Equal(CheckInState.Pending, Assert.Single(await CheckInsAsync(id)).State);

        // Short-lived: once the block is over it no longer works.
        At(6, "10:31");
        Assert.Equal(HttpStatusCode.Gone, (await AnswerAsync(token, "start", noa)).StatusCode);
        Assert.False(await _host.AsOrgAsync((_, db) => db.TimeEntries.AnyAsync(e => e.UserId == id, Ct)));
    }

    // ---------- Slack ----------

    private async Task LinkSlackAsync(Guid userId, string slackUser) => await _host.AsOrgAsync(async (_, db) =>
    {
        db.ExternalIdentities.Add(new ExternalIdentity { UserId = userId, Provider = "slack", ExternalUserId = $"T0HALDEN:{slackUser}", Login = "@" + slackUser, Confirmed = true });
        await Task.CompletedTask;
    });

    private async Task<HttpResponseMessage> ClickAsync(string slackUser, string actionId, string? value, string? secret = CheckInHost.SigningSecret, DateTimeOffset? at = null)
    {
        var payload = JsonSerializer.Serialize(new
        {
            type = "block_actions",
            user = new { id = slackUser, team_id = "T0HALDEN" },
            team = new { id = "T0HALDEN" },
            actions = new[] { new { action_id = actionId, value } },
        });
        var body = Encoding.UTF8.GetBytes("payload=" + Uri.EscapeDataString(payload));
        var ts = (at ?? factory.Clock.GetUtcNow()).ToUnixTimeSeconds();
        using var request = new HttpRequestMessage(HttpMethod.Post, SlackInteractivityModule.Path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        request.Headers.Add("X-Slack-Request-Timestamp", ts.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("X-Slack-Signature", SlackEventsModule.Sign(secret ?? "wrong", ts, body));
        return await _host.Anonymous().SendAsync(request, Ct);
    }

    private static JsonElement Parse(System.Text.Json.Nodes.JsonArray blocks) => JsonDocument.Parse(blocks.ToJsonString()).RootElement;

    [Fact]
    public async Task In_slack_a_check_in_is_a_dm_with_buttons_and_only_its_own_person_s_verified_click_counts()
    {
        At(6, "08:00");
        var (client, id, endpoint) = await PushPersonAsync("maya");
        await LinkSlackAsync(id, "U0MAYA");
        var info = (await Json(await client.GetAsync("/api/notifications", Ct))).GetProperty("slack");
        Assert.True(info.GetProperty("bot").GetBoolean());
        Assert.True(info.GetProperty("connected").GetBoolean());
        Assert.True(info.GetProperty("interactive").GetBoolean());
        (await client.PutAsJsonAsync("/api/notifications/settings", new { actNow = true, needsYou = true, morning = true, checkIns = true, channel = "slack" }, Ct)).EnsureSuccessStatusCode();

        var task = await TaskAsync(id, "Acme renewal prep", J(6, "10:00"), 60);
        At(6, "10:01");
        await _host.TickAsync();

        // Slack only: no push, one DM with the question and its buttons.
        Assert.Empty(_host.Push.To(endpoint));
        var dm = Assert.Single(_host.Bot.To("U0MAYA"));
        var blocks = Parse(dm.Blocks);
        Assert.Equal("Acme renewal prep — starting now?", blocks[0].GetProperty("text").GetProperty("text").GetString());
        Assert.Equal("plain_text", blocks[0].GetProperty("text").GetProperty("type").GetString());
        var buttons = blocks.EnumerateArray().Single(b => b.GetProperty("type").GetString() == "actions").GetProperty("elements").EnumerateArray().ToList();
        Assert.Equal(["kept:start", "kept:later15", "kept:skip"], buttons.Select(b => b.GetProperty("action_id").GetString()).ToArray());
        var token = buttons[0].GetProperty("value").GetString()!;

        // Unsigned, mis-signed or stale requests are refused before anything is read.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ClickAsync("U0MAYA", "kept:start", token, secret: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ClickAsync("U0MAYA", "kept:start", token, at: factory.Clock.GetUtcNow().AddMinutes(-10))).StatusCode);
        // Someone else clicking a forwarded copy: acknowledged, ignored.
        Assert.Equal(HttpStatusCode.OK, (await ClickAsync("U0OTHER", "kept:start", token)).StatusCode);
        Assert.Equal(CheckInState.Pending, Assert.Single(await CheckInsAsync(id)).State);

        // Maya's own click starts it, and the DM says so in place of the buttons.
        At(6, "10:03");
        Assert.Equal(HttpStatusCode.OK, (await ClickAsync("U0MAYA", "kept:start", token)).StatusCode);
        var answered = Assert.Single(await CheckInsAsync(id));
        Assert.Equal((CheckInState.Answered, "start", "slack"), (answered.State, answered.Answer, answered.AnsweredVia));
        Assert.True(await _host.AsOrgAsync((_, db) => db.TimeEntries.AnyAsync(e => e.WorkItemId == task && e.Start == J(6, "10:03") && e.End == null, Ct)));
        var update = Assert.Single(_host.Bot.Updated);
        Assert.Equal((dm.Channel, dm.Ts), (update.Channel, update.Ts));
        var after = Parse(update.Blocks);
        Assert.DoesNotContain(after.EnumerateArray(), b => b.GetProperty("type").GetString() == "actions");
        Assert.Equal("✓ Started 10:03", after[1].GetProperty("elements")[0].GetProperty("text").GetString());

        // A second click on a stale copy changes nothing.
        Assert.Equal(HttpStatusCode.OK, (await ClickAsync("U0MAYA", "kept:start", token)).StatusCode);
        Assert.Single(_host.Bot.Updated);

        // Act now goes to the same DM, in Kept's words with a link back; nothing to the phone.
        await _host.AsOrgAsync(async (_, db) =>
        {
            var item = new WorkItem { Title = "Signup · Lumen Labs", OwnerId = id, CreatedById = id, Status = WorkStatus.Open, CreatedAt = J(6, "10:05"), UpdatedAt = J(6, "10:05") };
            db.WorkItems.Add(item);
            db.Alerts.Add(new Kept.Core.Alerts.Alert { UserId = id, Kind = Kept.Core.Alerts.AlertKind.PolicyTask, Level = Kept.Core.Alerts.AlertLevel.ActNow, WorkItemId = item.Id, Text = item.Title, DueAt = J(6, "11:00"), CreatedAt = J(6, "10:05") });
            await Task.CompletedTask;
        });
        At(6, "10:05");
        await _host.TickAsync();
        At(6, "10:06");
        await _host.TickAsync();
        var alert = _host.Bot.To("U0MAYA")[^1];
        var alertBlocks = Parse(alert.Blocks);
        Assert.Equal("Act now · Signup · Lumen Labs", alertBlocks[0].GetProperty("text").GetProperty("text").GetString());
        Assert.StartsWith("<https://kept.example.com/today?task=", alertBlocks[2].GetProperty("elements")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Empty(_host.Push.To(endpoint));
    }

    [Fact]
    public async Task Without_the_bot_slack_is_unavailable_and_pushes_still_arrive()
    {
        var host = CheckInHost.For(factory, bot: false);
        At(6, "08:00");
        var (_, id) = await host.PersonAsync("tom.checkin@example.com", Zone, SundayToThursday);
        var client = await host.LoginAsync("tom.checkin@example.com");
        var endpoint = await PushHost.DeviceAsync(client, "tom");
        await LinkSlackAsync(id, "U0TOM");
        Assert.False((await Json(await client.GetAsync("/api/notifications", Ct))).GetProperty("slack").GetProperty("bot").GetBoolean());
        (await client.PutAsJsonAsync("/api/notifications/settings", new { actNow = true, needsYou = true, morning = true, channel = "slack" }, Ct)).EnsureSuccessStatusCode();

        await TaskAsync(id, "Vendor call notes", J(6, "14:00"), 30);
        At(6, "14:01");
        await host.TickAsync();
        Assert.Equal("Vendor call notes — starting now?", Assert.Single(host.Push.To(endpoint)).Title);
        Assert.Empty(host.Bot.Posted);
    }

    [Fact]
    public async Task An_admin_adds_the_bot_token_only_after_slack_accepts_it()
    {
        var host = CheckInHost.For(factory, bot: false);
        await factory.ManagerAsync();
        var admin = await host.LoginAsync("dana@example.com");
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/connector-apps/slack", new { botToken = "xoxp-a-user-token" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/connector-apps/slack", new { botToken = "xoxb-refused" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/connector-apps/google", new { botToken = FakeSlackBot.Token }, Ct)).StatusCode);

        var saved = await Json(await admin.PutAsJsonAsync("/api/connector-apps/slack", new { botToken = FakeSlackBot.Token }, Ct));
        var bot = saved.GetProperty("bot");
        Assert.True(bot.GetProperty("hasBotToken").GetBoolean());
        Assert.Equal("https://kept.example.com/api/hooks/slack/interactivity", bot.GetProperty("interactivityUrl").GetString());
        Assert.True(bot.GetProperty("reachable").GetBoolean());
        Assert.Equal(["chat:write", "im:write"], bot.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal("database", saved.GetProperty("sources").GetProperty("botToken").GetString());
        // Never returned, and stored encrypted.
        Assert.DoesNotContain(FakeSlackBot.Token, saved.GetRawText(), StringComparison.Ordinal);
        var stored = await host.AsOrgAsync((_, db) => db.ConnectorApps.AsNoTracking().SingleAsync(a => a.Key == "slack", Ct));
        Assert.NotEqual(FakeSlackBot.Token, stored.BotTokenCiphertext);

        // Now people's settings show Slack DMs as available once they connect their Slack.
        var (member, _) = await host.PersonAsync("ari.checkin@example.com", Zone, SundayToThursday);
        var slack = (await Json(await member.GetAsync("/api/notifications", Ct))).GetProperty("slack");
        Assert.True(slack.GetProperty("bot").GetBoolean());
        Assert.False(slack.GetProperty("connected").GetBoolean());

        var removed = await Json(await admin.PutAsJsonAsync("/api/connector-apps/slack", new { removeBotToken = true }, Ct));
        Assert.False(removed.GetProperty("bot").GetProperty("hasBotToken").GetBoolean());
    }
}
