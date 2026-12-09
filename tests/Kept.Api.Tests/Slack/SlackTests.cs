using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kept.Api.Sources.Slack;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Slack;

/// <summary>
/// Slack end to end over the fake workspace: per-person OAuth with consent, DMs awaiting a reply, mentions (own and
/// group), "already replied", done in Slack, the admin's ignored channels and bots, reminders, the cursor and rate
/// limits, disconnect (revoked), privacy, and the signed Events API nudge.
/// </summary>
public sealed class SlackTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SlackHost _host = SlackHost.For(factory);

    private FakeSlack Slack => _host.Slack;

    private DateTimeOffset Now => factory.Clock.GetUtcNow();

    /// <summary>A Kept member and their Slack self, plus Dana and Tom in the workspace.</summary>
    private async Task<(HttpClient Client, Guid Id, string Slack)> PersonAsync(string key)
    {
        factory.NextMondayMorning();
        var me = await _host.MemberAsync($"{key}.slack@example.com");
        var slackId = "U" + key.ToUpperInvariant();
        Slack.Person(slackId, key, key[..1].ToUpperInvariant() + key[1..] + " Cohen");
        Slack.Person("U0DANA", "dana", "Dana Levi");
        Slack.Person("U0TOM", "tom", "Tom Weiss");
        Slack.Person("U0BOT", "deploybot", "Deploy bot", bot: true);
        await WaitsAsync(unread: 0, read: 0);
        return (me.Client, me.Id, slackId);
    }

    /// <summary>The admin's DM waits (org-wide); most tests count a DM as soon as it is seen.</summary>
    private Task WaitsAsync(int unread, int read) => _host.AsOrgAsync(async (_, db) =>
    {
        var row = await db.SlackSettings.FirstOrDefaultAsync(Ct);
        if (row is null)
        {
            row = new SlackSettings { OrgId = db.CurrentOrgId!.Value };
            db.SlackSettings.Add(row);
        }

        (row.UnreadWaitMinutes, row.ReadWaitMinutes) = (unread, read);
        await db.SaveChangesAsync(Ct);
        return 0;
    });

    private Task<SlackCursor> CursorAsync(Guid connectionId) => _host.AsOrgAsync(async (_, db) =>
        SlackCursor.Parse(await db.Connections.Where(c => c.Id == connectionId).Select(c => c.SyncCursor).SingleAsync(Ct)));

    [Fact]
    public async Task Each_person_connects_their_own_slack_with_consent_and_a_manager_sees_connected_only()
    {
        var (client, id, slackId) = await PersonAsync("maya");

        var noConsent = await _host.ConnectAsync(client, slackId, consent: false);
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);

        // Unticked permissions: nothing stored, the token is revoked.
        Slack.GrantedScopes = "search:read,users:read";
        var partial = await _host.ConnectAsync(client, slackId);
        Assert.Equal("/settings/connections?slack=scope", partial.Headers.Location?.OriginalString);
        Assert.True(Slack.WasRevoked(slackId));
        Slack.GrantedScopes = string.Join(',', SlackScopes.All);

        var connectionId = await _host.ConnectedAsync(client, slackId);
        var stored = await _host.AsOrgAsync(async (sp, db) =>
        {
            var c = await db.Connections.AsNoTracking().SingleAsync(x => x.Id == connectionId, Ct);
            var identity = await db.ExternalIdentities.AsNoTracking().SingleAsync(i => i.UserId == id && i.Provider == "slack", Ct);
            return (c, identity, Creds: SlackCredentials.FromJson(sp.GetRequiredService<ISecretProtector>().Unprotect(c.CredentialsCiphertext!)));
        });
        Assert.Equal((ConnectionScope.User, id), (stored.c.Scope, stored.c.UserId));
        Assert.Equal(($"{FakeSlack.Team}:{slackId}", "@maya"), (stored.identity.ExternalUserId, stored.identity.Login));
        Assert.StartsWith(FakeSlack.TokenOf(slackId), stored.Creds.AccessToken, StringComparison.Ordinal);
        Assert.Equal((slackId, FakeSlack.Team, FakeSlack.TeamUrl), (stored.Creds.UserId, stored.Creds.TeamId, stored.Creds.Url));

        // The same Slack account can't speak for a second Kept person.
        var other = await _host.MemberAsync("other.slack@example.com");
        Assert.Equal("/settings/connections?slack=taken", (await _host.ConnectAsync(other.Client, slackId)).Headers.Location?.OriginalString);

        Slack.Dm("D0MAYA1", slackId, "U0DANA");
        Slack.Post("D0MAYA1", "U0DANA", "Can you check the Brightpath numbers?", Now.AddMinutes(-20));
        await _host.SyncAsync(client, connectionId);
        Assert.Single(await _host.IncomingAsync(client));

        var status = await client.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        var slack = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "slack");
        Assert.True(slack.GetProperty("connected").GetBoolean());
        Assert.True(slack.GetProperty("needsConsent").GetBoolean());
        Assert.Equal(1, slack.GetProperty("today").GetProperty("received").GetInt32());

        // Dana (admin and manager): Maya has Slack connected, yes or no. Never what came in.
        var dana = await _host.LoginAsync("dana@example.com");
        var team = (await dana.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct)).GetProperty("team").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == id);
        Assert.True(team.GetProperty("connected").GetProperty("slack").GetBoolean());
        Assert.Empty(await _host.IncomingAsync(dana));
        Assert.Empty(await _host.IncomingAsync(other.Client));
        var mayaItem = (await _host.IncomingAsync(client))[0].GetProperty("id").GetGuid();
        Assert.NotEqual(HttpStatusCode.OK, (await dana.GetAsync($"/api/incoming/{mayaItem}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dana.PostAsync($"/api/connections/{connectionId}/sync", null, Ct)).StatusCode);
        var danaConnections = await dana.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        Assert.DoesNotContain(danaConnections.GetProperty("mine").EnumerateArray(), c => c.GetProperty("id").GetGuid() == connectionId);
        Assert.DoesNotContain(danaConnections.GetProperty("org").EnumerateArray(), c => c.GetProperty("id").GetGuid() == connectionId);
    }

    [Fact]
    public async Task A_dm_waiting_for_a_reply_becomes_work_and_the_reply_suggests_done()
    {
        var (client, id, me) = await PersonAsync("noa");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0NOA1", me, "U0DANA");
        var first = Slack.Post("D0NOA1", "U0DANA", "Hi <@" + me + ">", Now.AddMinutes(-40));
        Slack.Post("D0NOA1", "U0DANA", "Can you send <https://docs.example/q4|the Q4 deck> before 3?", Now.AddMinutes(-30));

        await _host.SyncAsync(client, connectionId);

        var item = Assert.Single(await _host.IncomingAsync(client));
        Assert.Equal("messageAwaitingReply", item.GetProperty("kind").GetString());
        Assert.Equal("DM from Dana Levi", item.GetProperty("title").GetString());
        Assert.Equal("Can you send the Q4 deck before 3?", item.GetProperty("snippet").GetString());
        Assert.Equal(("Dana Levi", "@dana"), (item.GetProperty("actorName").GetString(), item.GetProperty("channel").GetString()));
        Assert.Equal(SlackTs.Permalink(FakeSlack.TeamUrl, "D0NOA1", first), item.GetProperty("url").GetString());
        Assert.Equal("created", item.GetProperty("outcome").GetString());
        var row = await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().SingleAsync(s => s.UserId == id && s.Provider == "slack", Ct));
        Assert.Equal(($"dm:D0NOA1:{first}", $"D0NOA1:{first}"), (row.ExternalId, row.ThreadId));
        Assert.Contains("https://docs.example/q4", row.RelatedUrls);

        // Another message before Noa answers: still the same signal, nothing new to plan.
        factory.Clock.Set(Now.AddMinutes(10));
        Slack.Post("D0NOA1", "U0DANA", "Or tomorrow morning is fine too", Now.AddMinutes(-1));
        await _host.SyncAsync(client, connectionId);
        item = Assert.Single(await _host.IncomingAsync(client));
        Assert.Equal("Or tomorrow morning is fine too", item.GetProperty("snippet").GetString());

        // Noa replies in Slack: done in the source, Kept suggests done.
        factory.Clock.Set(Now.AddMinutes(10));
        Slack.Post("D0NOA1", me, "Sent!", Now.AddMinutes(-1));
        await _host.SyncAsync(client, connectionId);
        item = Assert.Single(await _host.IncomingAsync(client));
        Assert.True(item.GetProperty("resolvedInSource").GetBoolean());
        Assert.True(item.GetProperty("suggestDone").GetBoolean());

        // A bare acknowledgement after the reply is not.
        factory.Clock.Set(Now.AddMinutes(10));
        Slack.Post("D0NOA1", "U0DANA", "great, thanks! :+1:", Now.AddMinutes(-1));
        await _host.SyncAsync(client, connectionId);
        Assert.Single(await _host.IncomingAsync(client));

        // A new ask after the reply is new work.
        factory.Clock.Set(Now.AddMinutes(10));
        Slack.Post("D0NOA1", "U0DANA", "Thanks! One more: the Northwind quote?", Now.AddMinutes(-1));
        await _host.SyncAsync(client, connectionId);
        Assert.Equal(2, (await _host.IncomingAsync(client)).Count);
    }

    [Fact]
    public async Task A_dm_waits_before_it_counts_longer_while_unread()
    {
        var (client, _, me) = await PersonAsync("eden");
        var connectionId = await _host.ConnectedAsync(client, me);
        await WaitsAsync(unread: 120, read: 15);
        Slack.Dm("D0EDEN1", me, "U0DANA");
        Slack.Dm("D0EDEN2", me, "U0TOM");
        Slack.Post("D0EDEN1", "U0DANA", "Can you look at the Halden contract", Now.AddMinutes(-5));
        Slack.Post("D0EDEN2", "U0TOM", "Got a minute for the roadmap", Now.AddMinutes(-5));

        // Five minutes in: both inside the shorter wait, and Slack isn't even asked whether they were read.
        Slack.Calls.Clear();
        await _host.SyncAsync(client, connectionId);
        Assert.Empty(await _host.IncomingAsync(client));
        Assert.Equal(0, Slack.CallsTo("conversations.info"));
        Assert.Equal(2, (await CursorAsync(connectionId)).Waiting?.Count);

        // Half an hour in: Eden read Tom's, so it counts; Dana's is unread and keeps waiting.
        factory.Clock.Set(Now.AddMinutes(25));
        Slack.LastRead["D0EDEN2"] = Slack.Messages["D0EDEN2"][^1].Ts;
        await _host.SyncAsync(client, connectionId);
        Assert.Equal(["DM from Tom Weiss"], (await _host.IncomingAsync(client)).Select(i => i.GetProperty("title").GetString()).ToArray());

        // Two hours in, still unread: it counts too, from the message that started the wait.
        factory.Clock.Set(Now.AddMinutes(95));
        await _host.SyncAsync(client, connectionId);
        var dana = Assert.Single(await _host.IncomingAsync(client), i => i.GetProperty("title").GetString() == "DM from Dana Levi");
        Assert.Equal("Can you look at the Halden contract", dana.GetProperty("snippet").GetString());
        Assert.Null((await CursorAsync(connectionId)).Waiting);
        await WaitsAsync(unread: 0, read: 0);
    }

    [Fact]
    public async Task A_mention_waits_too_and_the_search_reads_it_again()
    {
        var (client, _, me) = await PersonAsync("avi");
        var connectionId = await _host.ConnectedAsync(client, me);
        await WaitsAsync(unread: 120, read: 15);
        Slack.Channel("C0AVICH1", "ops", me, "U0TOM");
        var ts = Slack.Post("C0AVICH1", "U0TOM", $"<@{me}> can you check the EKS upgrade plan", Now.AddMinutes(-20));

        await _host.SyncAsync(client, connectionId);
        Assert.Empty(await _host.IncomingAsync(client));
        Assert.False(SlackTs.After((await CursorAsync(connectionId)).MentionsOldest!, ts));

        factory.Clock.Set(Now.AddHours(2));
        await _host.SyncAsync(client, connectionId);
        Assert.Equal("mention", Assert.Single(await _host.IncomingAsync(client)).GetProperty("kind").GetString());
        await WaitsAsync(unread: 0, read: 0);
    }

    [Fact]
    public async Task A_dm_answered_inside_its_wait_never_shows()
    {
        var (client, _, me) = await PersonAsync("roni");
        var connectionId = await _host.ConnectedAsync(client, me);
        await WaitsAsync(unread: 120, read: 15);
        Slack.Dm("D0RONI1", me, "U0DANA");
        Slack.Post("D0RONI1", "U0DANA", "Lunch at 1?", Now.AddMinutes(-5));
        await _host.SyncAsync(client, connectionId);

        factory.Clock.Set(Now.AddMinutes(30));
        Slack.Post("D0RONI1", me, "Sure", Now.AddMinutes(-20));
        await _host.SyncAsync(client, connectionId);
        factory.Clock.Set(Now.AddHours(3));
        await _host.SyncAsync(client, connectionId);
        Assert.Empty(await _host.IncomingAsync(client));
        Assert.Null((await CursorAsync(connectionId)).Waiting);
        await WaitsAsync(unread: 0, read: 0);
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("Ok, thanks!", true)]
    [InlineData("great, thanks! :+1:", true)]
    [InlineData("👍", true)]
    [InlineData("<@U0NOA> thank you so much 🙏", true)]
    [InlineData("סבבה, תודה רבה", true)]
    [InlineData("yes?", false)]
    [InlineData("yes, but can you also send the deck", false)]
    [InlineData("Thanks! One more: the Northwind quote", false)]
    [InlineData("", false)]
    public void Acknowledgements_are_told_apart_from_messages(string text, bool ack) =>
        Assert.Equal(ack, SlackText.IsAcknowledgement(text));

    [Fact]
    public async Task No_signal_when_the_person_already_replied_or_the_sender_is_a_bot()
    {
        var (client, _, me) = await PersonAsync("sam");
        // Settings are org-wide and tests share the database, so don't depend on another test's choice.
        var admin = await _host.LoginAsync("dana@example.com");
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/slack/settings", new { countBots = false }, Ct)).StatusCode);
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0SAM1", me, "U0DANA");
        Slack.Post("D0SAM1", "U0DANA", "Lunch at 1?", Now.AddMinutes(-40));
        Slack.Post("D0SAM1", me, "Sure", Now.AddMinutes(-35));
        Slack.Dm("D0SAM2", me, "U0TOM");
        var asked = Slack.Post("D0SAM2", "U0TOM", "Can you review my notes?", Now.AddMinutes(-30));
        Slack.Post("D0SAM2", me, "On it", Now.AddMinutes(-25), threadTs: asked);
        Slack.Dm("D0SAM3", me, "U0BOT");
        Slack.Post("D0SAM3", "U0BOT", "Deploy finished", Now.AddMinutes(-20), botId: "B0DEPLOY");
        Slack.GroupDm("G0SAMGRP", me, "U0DANA", "U0TOM");
        Slack.Post("G0SAMGRP", "U0TOM", "Who takes the Halden call?", Now.AddMinutes(-15));

        await _host.SyncAsync(client, connectionId);

        // Only the group DM is waiting on Sam.
        var item = Assert.Single(await _host.IncomingAsync(client));
        Assert.Equal(("messageAwaitingReply", "Group DM · Tom Weiss"), (item.GetProperty("kind").GetString(), item.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Mentions_of_the_person_or_their_group_in_their_channels_become_signals_and_a_thread_reply_resolves_them()
    {
        var (client, id, me) = await PersonAsync("oren");
        var admin = await _host.LoginAsync("dana@example.com");
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/slack/settings", new { ignoredChannels = new[] { "#Random" }, countBots = false }, Ct)).StatusCode);
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Channel("C0SALES01", "sales", me, "U0TOM", "U0DANA");
        Slack.Channel("C0RANDOM1", "random", me, "U0TOM");
        Slack.Channel("C0OTHER01", "other", "U0TOM");
        Slack.Groups.Add((new SlackUserGroup("S0OWNERS", "account-owners"), [me]));

        var asked = Slack.Post("C0SALES01", "U0TOM", $"<@{me}> do we have the Northwind deck?", Now.AddMinutes(-50));
        var answered = Slack.Post("C0SALES01", "U0DANA", $"<@{me}> lunch order?", Now.AddMinutes(-45));
        Slack.Post("C0SALES01", me, "Pizza", Now.AddMinutes(-44), threadTs: answered);
        Slack.Post("C0RANDOM1", "U0TOM", $"<@{me}> look at this cat", Now.AddMinutes(-40));
        Slack.Post("C0OTHER01", "U0TOM", $"<@{me}> fyi", Now.AddMinutes(-35));
        var grouped = Slack.Post("C0SALES01", "U0DANA", "<!subteam^S0OWNERS|@account-owners> update close dates by Thursday", Now.AddMinutes(-30));
        Slack.Post("C0SALES01", "U0BOT", $"<@{me}> build failed", Now.AddMinutes(-25), botId: "B0DEPLOY");

        await _host.SyncAsync(client, connectionId);

        var items = await _host.IncomingAsync(client);
        Assert.Equal(2, items.Count);
        var mention = items.Single(i => i.GetProperty("title").GetString() == "Mention by Tom Weiss in #sales");
        Assert.Equal(("mention", "#sales"), (mention.GetProperty("kind").GetString(), mention.GetProperty("channel").GetString()));
        Assert.Equal("@Oren Cohen do we have the Northwind deck?", mention.GetProperty("snippet").GetString());
        Assert.Contains(items, i => i.GetProperty("title").GetString() == "Group mention by Dana Levi in #sales");
        var row = await _host.AsOrgAsync((_, db) => db.IncomingSignals.AsNoTracking().SingleAsync(s => s.UserId == id && s.ExternalId == $"mention:C0SALES01:{asked}", Ct));
        Assert.Equal($"C0SALES01:{asked}", row.ThreadId);
        Assert.Contains(Slack.Calls, c => c.Method == "search.messages" && c.Arg!.StartsWith("<!subteam^S0OWNERS>", StringComparison.Ordinal));

        // Bots count once the admin says so.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/connections/slack/settings", new { ignoredChannels = new[] { "random" }, countBots = true }, Ct)).StatusCode);
        Slack.Post("C0SALES01", "U0BOT", $"<@{me}> build failed again", Now.AddMinutes(-5), botId: "B0DEPLOY");
        await _host.SyncAsync(client, connectionId);
        Assert.Contains(await _host.IncomingAsync(client), i => i.GetProperty("actorName").GetString() == "Deploy bot");

        // Oren answers Tom in the thread: done in Slack.
        factory.Clock.Set(Now.AddMinutes(5));
        Slack.Post("C0SALES01", me, "Yes, sending now", Now.AddMinutes(-1), threadTs: asked);
        await _host.SyncAsync(client, connectionId);
        mention = (await _host.IncomingAsync(client)).Single(i => i.GetProperty("title").GetString() == "Mention by Tom Weiss in #sales");
        Assert.True(mention.GetProperty("resolvedInSource").GetBoolean());
        Assert.True(mention.GetProperty("suggestDone").GetBoolean());
    }

    [Fact]
    public async Task The_cursor_moves_on_and_a_rate_limit_pauses_without_losing_anything()
    {
        var (client, _, me) = await PersonAsync("lior");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0LIOR1", me, "U0DANA");
        Slack.Dm("D0LIOR2", me, "U0TOM");
        Slack.Channel("C0LIORCH", "sales", me, "U0TOM");
        // Both DMs busy this week, so every pass reads them (quiet ones wait for the sweep).
        Slack.Post("D0LIOR1", me, "Morning", Now.AddHours(-2));
        Slack.Post("D0LIOR2", me, "Morning", Now.AddHours(-2));

        // First pass: search is rate limited; DMs still go through. Mentions wait for the next pass.
        Slack.RateLimitOnce.Enqueue("search.messages");
        Slack.Post("C0LIORCH", "U0TOM", $"<@{me}> can you join the call?", Now.AddMinutes(-10));
        var start = Now;
        var result = await _host.SyncAsync(client, connectionId);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("error").ValueKind);
        var cursor = await CursorAsync(connectionId);
        Assert.Equal(SlackTs.From(start.AddDays(-7)), cursor.MentionsOldest);
        Assert.Equal(SlackTs.From(start.AddMinutes(-1)), cursor.DmOldest);
        Assert.Null(cursor.DmAfter);
        var firstHistory = Slack.Calls.First(c => c.Method == "conversations.history");
        Assert.Equal(SlackTs.From(start.AddDays(-7)), firstHistory.Oldest);
        Assert.Empty(await _host.IncomingAsync(client));

        // Second pass: DMs are limited half way (the first DM read, then a 429): the round resumes after it.
        factory.Clock.Set(Now.AddMinutes(5));
        Slack.Post("D0LIOR1", "U0DANA", "Quick question about Halden", Now.AddMinutes(-1));
        Slack.Post("D0LIOR2", "U0TOM", "Got a minute?", Now.AddMinutes(-1));
        Slack.Calls.Clear();
        Slack.LimitNth("conversations.history", 2);
        await _host.SyncAsync(client, connectionId);
        cursor = await CursorAsync(connectionId);
        Assert.Equal("D0LIOR1", cursor.DmAfter);
        Assert.NotNull(cursor.DmRoundStart);
        Assert.Equal(SlackTs.From(start.AddMinutes(5 - 15)), cursor.MentionsOldest);
        var items = await _host.IncomingAsync(client);
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "mention");
        Assert.Contains(items, i => i.GetProperty("title").GetString() == "DM from Dana Levi");
        Assert.DoesNotContain(items, i => i.GetProperty("title").GetString() == "DM from Tom Weiss");
        // The read reused the cursor: history from the last round's start.
        Assert.Contains(Slack.Calls, c => c.Method == "conversations.history" && c.Arg == "D0LIOR1" && c.Oldest == SlackTs.From(start.AddMinutes(-1)));

        // Third pass: only the rest of the round, then a new round starts.
        Slack.Calls.Clear();
        await _host.SyncAsync(client, connectionId);
        Assert.DoesNotContain(Slack.Calls, c => c.Method == "conversations.history" && c.Arg == "D0LIOR1");
        Assert.Contains(await _host.IncomingAsync(client), i => i.GetProperty("title").GetString() == "DM from Tom Weiss");
        cursor = await CursorAsync(connectionId);
        Assert.Null(cursor.DmAfter);
        Assert.Null(cursor.DmRoundStart);
    }

    [Fact]
    public async Task Reminders_become_action_items_with_their_time_and_completing_one_resolves_it()
    {
        var (client, _, me) = await PersonAsync("gal");
        var connectionId = await _host.ConnectedAsync(client, me);
        var due = Now.AddHours(5);
        Slack.Reminders[me] = [new SlackReminder("Rm0GAL1", me, "send the signed renewal to Adèle", due.ToUnixTimeSeconds(), 0, false),
            new SlackReminder("Rm0GAL2", me, "standup notes", due.ToUnixTimeSeconds(), 0, true)];

        await _host.SyncAsync(client, connectionId);
        var item = Assert.Single(await _host.IncomingAsync(client));
        Assert.Equal(("actionItem", "Reminder: send the signed renewal to Adèle"), (item.GetProperty("kind").GetString(), item.GetProperty("title").GetString()));
        Assert.Equal(due.ToUnixTimeSeconds(), item.GetProperty("dueAt").GetDateTimeOffset().ToUnixTimeSeconds());

        Slack.Reminders[me] = [new SlackReminder("Rm0GAL1", me, "send the signed renewal to Adèle", due.ToUnixTimeSeconds(), Now.ToUnixTimeSeconds(), false)];
        await _host.SyncAsync(client, connectionId);
        Assert.True(Assert.Single(await _host.IncomingAsync(client)).GetProperty("suggestDone").GetBoolean());
    }

    [Fact]
    public async Task Disconnecting_revokes_the_token_and_removes_what_kept_read()
    {
        var (client, id, me) = await PersonAsync("yael");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0YAEL1", me, "U0DANA");
        Slack.Post("D0YAEL1", "U0DANA", "Are you free at 4?", Now.AddMinutes(-10));
        await _host.SyncAsync(client, connectionId);
        Assert.Single(await _host.IncomingAsync(client));

        var stranger = await _host.MemberAsync("stranger.slack@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.Client.DeleteAsync($"/api/connections/{connectionId}", Ct)).StatusCode);
        Assert.Empty(Slack.Revoked);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/connections/{connectionId}", Ct)).StatusCode);
        Assert.True(Slack.WasRevoked(me));
        Assert.Empty(await _host.IncomingAsync(client));
        var left = await _host.AsOrgAsync(async (_, db) => (
            await db.Connections.AnyAsync(c => c.Id == connectionId, Ct),
            await db.ExternalIdentities.AnyAsync(i => i.UserId == id && i.Provider == "slack", Ct),
            await db.JobLeases.AnyAsync(j => j.ConnectionId == connectionId, Ct)));
        Assert.Equal((false, false, false), left);
    }

    [Fact]
    public async Task A_revoked_token_marks_the_connection_for_reconnecting()
    {
        var (client, _, me) = await PersonAsync("ido");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.RevokedUsers.Add(me);
        Assert.Equal("auth", (await _host.SyncAsync(client, connectionId)).GetProperty("error").GetString());
        var connections = await client.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        Assert.Equal("NeedsAttention", connections.GetProperty("mine").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == connectionId).GetProperty("status").GetString(), ignoreCase: true);
    }

    [Fact]
    public async Task Only_admins_change_the_slack_settings()
    {
        var (client, _, _) = await PersonAsync("rina");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/connections/slack/settings", new { countBots = true }, Ct)).StatusCode);
        var info = await client.GetFromJsonAsync<JsonElement>("/api/connections/slack", Ct);
        Assert.True(info.GetProperty("configured").GetBoolean());
        Assert.Equal(JsonValueKind.Null, info.GetProperty("settings").ValueKind);
        Assert.Contains(info.GetProperty("scopes").EnumerateArray(), s => s.GetString() == "search:read");

        var admin = await _host.LoginAsync("dana@example.com");
        var saved = await (await admin.PutAsJsonAsync("/api/connections/slack/settings", new { ignoredChannels = new[] { "#Random", " random", "C0ABCDEF12", "" }, reminders = false }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(["#random", "C0ABCDEF12"], saved.GetProperty("ignoredChannels").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.False(saved.GetProperty("reminders").GetBoolean());
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/connections/slack", Ct)).GetProperty("settings").GetProperty("reminders").GetBoolean());
        var waits = await (await admin.PutAsJsonAsync("/api/connections/slack/settings", new { unreadWaitMinutes = 180, readWaitMinutes = 0 }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((180, 0), (waits.GetProperty("unreadWaitMinutes").GetInt32(), waits.GetProperty("readWaitMinutes").GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/connections/slack/settings", new { unreadWaitMinutes = 2000 }, Ct)).StatusCode);
        await admin.PutAsJsonAsync("/api/connections/slack/settings", new { ignoredChannels = Array.Empty<string>(), reminders = true, countBots = false, unreadWaitMinutes = 0, readWaitMinutes = 0 }, Ct);
    }

    private async Task<HttpResponseMessage> PostEventAsync(object payload, string? secret = SlackHost.SigningSecret, DateTimeOffset? at = null)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        var ts = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        using var request = new HttpRequestMessage(HttpMethod.Post, SlackEventsModule.Path) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("X-Slack-Request-Timestamp", ts.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("X-Slack-Signature", SlackEventsModule.Sign(secret ?? "wrong", ts, body));
        return await _host.Client().SendAsync(request, Ct);
    }

    [Fact]
    public async Task The_events_api_is_verified_with_the_signing_secret_and_only_nudges_the_sync()
    {
        var (client, _, me) = await PersonAsync("tal");
        var connectionId = await _host.ConnectedAsync(client, me);
        await _host.SyncAsync(client, connectionId);
        // The clock is stopped: Slack's timestamps are checked against it.
        var now = Now;

        var challenge = await PostEventAsync(new { type = "url_verification", challenge = "abc123" }, at: now);
        Assert.Equal(HttpStatusCode.OK, challenge.StatusCode);
        Assert.Equal("abc123", (await challenge.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("challenge").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostEventAsync(new { type = "url_verification", challenge = "x" }, secret: "forged", at: now)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostEventAsync(new { type = "url_verification", challenge = "x" }, at: now.AddMinutes(-6))).StatusCode);

        var before = await _host.AsOrgAsync((_, db) => db.JobLeases.AsNoTracking().Where(j => j.ConnectionId == connectionId).Select(j => j.NextRunAt).SingleAsync(Ct));
        Assert.True(before > now.AddMinutes(1));
        var message = await PostEventAsync(new
        {
            type = "event_callback",
            team_id = FakeSlack.Team,
            authorizations = new[] { new { user_id = "U0SOMEONE" } },
            @event = new { type = "message", channel = "C0SALES01", user = "U0TOM", text = $"<@{me}> ping", ts = "1.0" },
        }, at: now);
        Assert.Equal(HttpStatusCode.OK, message.StatusCode);
        var after = await _host.AsOrgAsync((_, db) => db.JobLeases.AsNoTracking().Where(j => j.ConnectionId == connectionId).Select(j => j.NextRunAt).SingleAsync(Ct));
        Assert.True(after <= now.AddSeconds(30));
        Assert.Empty(await _host.IncomingAsync(client));
        // A channel message leaves nothing behind (only DMs are read first).
        Assert.Null(await PendingAsync(connectionId));

        await PostEventAsync(new { type = "event_callback", team_id = FakeSlack.Team, @event = new { type = "tokens_revoked", tokens = new { oauth = new[] { me }, bot = Array.Empty<string>() } } }, at: now);
        var status = await _host.AsOrgAsync((_, db) => db.Connections.AsNoTracking().Where(c => c.Id == connectionId).Select(c => c.Status).SingleAsync(Ct));
        Assert.Equal(ConnectionStatus.NeedsAttention, status);
    }

    private Task<string?> PendingAsync(Guid connectionId) => _host.AsOrgAsync((_, db) =>
        db.Connections.AsNoTracking().Where(c => c.Id == connectionId).Select(c => c.PendingReads).SingleAsync(Ct));

    private string[] HistoryReads(string? slackUser = null) =>
        [.. Slack.Calls.Where(c => c.Method == "conversations.history" && (slackUser is null || c.Token.StartsWith(FakeSlack.TokenOf(slackUser), StringComparison.Ordinal))).Select(c => c.Arg ?? "")];

    [Fact]
    public async Task An_event_for_a_dm_reads_just_that_dm_at_the_next_sync()
    {
        var (client, _, me) = await PersonAsync("dor");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0DOR1", me, "U0DANA");
        Slack.Dm("D0DOR2", me, "U0TOM");
        Slack.GroupDm("G0DOR3", me, "U0DANA", "U0TOM");
        // The first sweep: all three quiet.
        await _host.SyncAsync(client, connectionId);

        factory.Clock.Set(Now.AddMinutes(5));
        var now = Now;
        var ts = Slack.Post("D0DOR2", "U0TOM", "Can you approve the Halden invoice?", now.AddSeconds(-5));
        // Slack names Tom's authorization, not Dor's: the DM's id still waits on Dor's connection.
        var sent = await PostEventAsync(new
        {
            type = "event_callback",
            team_id = FakeSlack.Team,
            authorizations = new[] { new { user_id = "U0TOM" } },
            @event = new { type = "message", channel = "D0DOR2", channel_type = "im", user = "U0TOM", text = "Can you approve the Halden invoice?", ts },
        }, at: now);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal("D0DOR2", await PendingAsync(connectionId));

        // The next sync reads that DM only: the others are quiet and the sweep isn't due.
        Slack.Calls.Clear();
        await _host.SyncAsync(client, connectionId);
        Assert.Equal(["D0DOR2"], HistoryReads());
        Assert.Equal("DM from Tom Weiss", Assert.Single(await _host.IncomingAsync(client)).GetProperty("title").GetString());
        Assert.Null(await PendingAsync(connectionId));

        // Now busy: every sync reads it, without another event.
        factory.Clock.Set(Now.AddMinutes(5));
        Slack.Calls.Clear();
        await _host.SyncAsync(client, connectionId);
        Assert.Equal(["D0DOR2"], HistoryReads());
    }

    [Fact]
    public async Task Quiet_dms_wait_for_the_hourly_sweep_which_reads_all_since_the_last_one()
    {
        var (client, _, me) = await PersonAsync("ori");
        var connectionId = await _host.ConnectedAsync(client, me);
        Slack.Dm("D0ORI1", me, "U0DANA");
        Slack.Dm("D0ORI2", me, "U0TOM");
        Slack.Post("D0ORI1", "U0DANA", "Old news", Now.AddDays(-10));
        Slack.Post("D0ORI2", me, "Let's talk later", Now.AddHours(-1));
        await _host.SyncAsync(client, connectionId);
        var cursor = await CursorAsync(connectionId);
        Assert.Equal(["D0ORI2"], cursor.Active!.Keys.ToArray());
        var swept = cursor.SweptAt;
        Assert.NotNull(swept);

        // Five minutes on: only the busy DM is read; Dana's new message in the quiet one isn't seen yet.
        factory.Clock.Set(Now.AddMinutes(5));
        Slack.Post("D0ORI1", "U0DANA", "Are you around next week?", Now.AddMinutes(-1));
        Slack.Calls.Clear();
        await _host.SyncAsync(client, connectionId);
        Assert.Equal(["D0ORI2"], HistoryReads());
        Assert.Empty(await _host.IncomingAsync(client));

        // An hour after the last sweep: the quiet DM is read from where that sweep started, so nothing is missed.
        factory.Clock.Set(Now.AddMinutes(60));
        Slack.Calls.Clear();
        await _host.SyncAsync(client, connectionId);
        Assert.Contains(Slack.Calls, c => c.Method == "conversations.history" && c.Arg == "D0ORI1" && c.Oldest == swept);
        Assert.Equal("DM from Dana Levi", Assert.Single(await _host.IncomingAsync(client)).GetProperty("title").GetString());
        Assert.Null((await CursorAsync(connectionId)).SweepStart);
    }

    [Fact]
    public async Task People_in_one_workspace_share_the_history_limit_so_each_sync_moves_on()
    {
        var (ada, _, adaSlack) = await PersonAsync("ada");
        var (ben, _, benSlack) = await PersonAsync("ben");
        var adaConnection = await _host.ConnectedAsync(ada, adaSlack);
        var benConnection = await _host.ConnectedAsync(ben, benSlack);
        const int dms = 60;
        for (var i = 0; i < dms; i++)
        {
            Slack.Dm($"D0ADA{i:00}", adaSlack, "U0DANA");
            Slack.Dm($"D0BEN{i:00}", benSlack, "U0TOM");
        }

        // Everyone connected to this workspace in this class's database splits the 50 a minute.
        var people = await _host.AsOrgAsync((_, db) => db.Connections.CountAsync(c => c.Provider == "slack" && c.Status == ConnectionStatus.Active
            && db.ExternalIdentities.Any(i => i.Provider == "slack" && i.UserId == c.UserId && i.ExternalUserId.StartsWith(FakeSlack.Team + ":")), Ct));
        var share = Math.Max(10, 50 / people);
        Assert.True(share * 2 <= 50);

        Slack.HistoryGate = new SlackRateGate(factory.Clock);
        // A tight minute: other syncs already used all but two shares.
        for (var i = 0; i < 50 - share * 2; i++)
        {
            Assert.True(Slack.HistoryGate.TryReserve(FakeSlack.Team, "conversations.history", TimeSpan.Zero, out _));
        }

        try
        {
            // Ada's first sweep takes only her share, so Ben's sync in the same minute still reads his.
            Slack.Calls.Clear();
            await _host.SyncAsync(ada, adaConnection);
            await _host.SyncAsync(ben, benConnection);
            Assert.Equal(share, HistoryReads(adaSlack).Length);
            Assert.Equal(share, HistoryReads(benSlack).Length);
            Assert.Equal($"D0ADA{share - 1:00}", (await CursorAsync(adaConnection)).SweepAfter);
            Assert.Equal($"D0BEN{share - 1:00}", (await CursorAsync(benConnection)).SweepAfter);

            // The next syncs carry on after where each paused; nothing is read twice.
            factory.Clock.Set(Now.AddMinutes(5));
            Slack.Calls.Clear();
            await _host.SyncAsync(ada, adaConnection);
            await _host.SyncAsync(ben, benConnection);
            Assert.Equal(Enumerable.Range(share, Math.Min(share, dms - share)).Select(i => $"D0ADA{i:00}").ToArray(), HistoryReads(adaSlack));
            Assert.Equal(Enumerable.Range(share, Math.Min(share, dms - share)).Select(i => $"D0BEN{i:00}").ToArray(), HistoryReads(benSlack));
        }
        finally
        {
            Slack.HistoryGate = null;
        }
    }
}
