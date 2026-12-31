using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Fireflies;
using Kept.Api.Sources.Sync;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Fireflies, through the org's connection: each action item in a meeting's summary whose owner is someone in Kept
/// becomes their task, waiting for their Accept with its time held tentatively. Groups and outside people are skipped.
/// When an item leaves the summary Kept suggests done. An admin connects it with a key Fireflies accepts.
/// </summary>
public sealed class FirefliesTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Thursday 3 December 2026, 09:00 in Malta (UTC+1).
    private static readonly DateTimeOffset Nine = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private static FirefliesMeeting Meeting(string id, string title, DateTimeOffset at, string? items, params string[] attendees) =>
        new(id, title, at, $"https://app.fireflies.ai/view/{id}", "dana@example.com", [.. attendees.Select(e => new FirefliesAttendee(e, null))], items);

    private Task NameAsync(Guid id, string name) => _host.AsOrgAsync(async (_, db) =>
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.DisplayName, name), Ct));

    /// <summary>The items from this test's meetings; other tests in the class share the database.</summary>
    private Task<List<IncomingSignal>> SignalsAsync(params string[] meetings) => _host.AsOrgAsync(async (_, db) =>
        await db.IncomingSignals.AsNoTracking().Where(s => s.Provider == SignalProviders.Fireflies && meetings.Contains(s.Channel)).ToListAsync(Ct));

    private Task<WorkItem> TaskAsync(Guid id) => _host.AsOrgAsync(async (_, db) => await db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == id, Ct));

    [Fact]
    public async Task Action_items_become_tasks_that_wait_for_their_owners_accept()
    {
        factory.Clock.Set(Nine);
        var admin = await _host.AdminAsync();
        var (maya, mayaId) = await _host.MemberAsync("maya.ff@example.com");
        var (_, noahId) = await _host.MemberAsync("noah@example.com");
        await NameAsync(mayaId, "Maya Cohen");
        await NameAsync(noahId, "Noah Bar");

        _host.Fireflies.Meetings.Add(Meeting("m1", "Brightpath weekly", Nine.AddHours(-2), """
            ##### **Quillon Team**

            - Complete internal fixes (10:29)

            ##### **Maya Cohen**

            - Send the renewal quote (11:11)
            - Check SSO pricing (12:31)

            ##### **Noah**

            - Review the contract (16:46)

            ##### **Dave Long**

            - Replace the affiliate links (19:36)
            """, "maya@personal.example", "noah@example.com", "dave@client.example"));
        // Not summarised yet: nothing to read, and the next pass looks again.
        _host.Fireflies.Meetings.Add(Meeting("m2", "Late summary", Nine.AddHours(-1), null));

        // A key Fireflies refuses is never saved.
        var refused = await admin.PutAsJsonAsync("/api/connections/fireflies", new { apiKey = "wrong" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.PutAsJsonAsync("/api/connections/fireflies", new { apiKey = FakeFireflies.GoodKey }, Ct)).StatusCode);

        var saved = await admin.PutAsJsonAsync("/api/connections/fireflies", new { apiKey = FakeFireflies.GoodKey }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();
        await _host.App.Services.GetRequiredService<SyncService>().RunDueAsync(Ct);

        // Maya's two items (two tasks, not one thread) and Noah's (first name, and he was in the meeting); not the group's or the client's.
        var signals = await SignalsAsync("Brightpath weekly", "Late summary");
        Assert.Equal(["Check SSO pricing", "Review the contract", "Send the renewal quote"], signals.Select(s => s.Title).Order().ToArray());
        Assert.All(signals, s => Assert.Equal((IntakeOutcome.Created, SignalKind.ActionItem, "Brightpath weekly"), (s.Outcome, s.Kind, s.Channel)));
        var quote = signals.Single(s => s.Title == "Send the renewal quote");
        Assert.Equal(mayaId, quote.UserId);
        Assert.StartsWith("https://app.fireflies.ai/view/m1#", quote.Url, StringComparison.Ordinal);
        Assert.Equal(noahId, signals.Single(s => s.Title == "Review the contract").UserId);

        var task = await TaskAsync(quote.WorkItemId!.Value);
        Assert.True(task.AwaitsAccept);
        Assert.Equal((mayaId, mayaId), (task.OwnerId, task.CreatedById));

        // The admin sees what the read found: two meetings, five items, three for people in Kept.
        var connections = await admin.GetFromJsonAsync<JsonElement>("/api/connections", Ct);
        var status = connections.GetProperty("org").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == connectionId).GetProperty("fireflies");
        Assert.Equal(("dana@example.com", 2, 5, 3), (status.GetProperty("account").GetString(), status.GetProperty("meetings").GetInt32(),
            status.GetProperty("items").GetInt32(), status.GetProperty("assigned").GetInt32()));

        // Needs attention: from the meeting, not from Maya herself; its time is held tentatively.
        var attention = await maya.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var waiting = attention.GetProperty("toAccept").EnumerateArray().ToList();
        Assert.Equal(2, waiting.Count);
        var entry = waiting.Single(x => x.GetProperty("task").GetProperty("id").GetGuid() == task.Id);
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("from").ValueKind);
        Assert.Equal("Fireflies · Brightpath weekly", entry.GetProperty("source").GetString());
        var held = Assert.Single(entry.GetProperty("held").EnumerateArray());
        Assert.True((await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{task.Id}/panel", Ct)).GetProperty("waiting").GetBoolean());

        // Accept takes the held time and makes it firm; Not relevant drops the other.
        (await maya.PostAsJsonAsync($"/api/tasks/{task.Id}/commit", new { dueAt = held.GetProperty("end").GetDateTimeOffset() }, Ct)).EnsureSuccessStatusCode();
        var sso = signals.Single(s => s.Title == "Check SSO pricing").WorkItemId!.Value;
        (await maya.PostAsJsonAsync($"/api/tasks/{sso}/not-relevant", new { }, Ct)).EnsureSuccessStatusCode();
        attention = await maya.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Empty(attention.GetProperty("toAccept").EnumerateArray());
        Assert.False((await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{task.Id}/panel", Ct)).GetProperty("waiting").GetBoolean());

        // Can't by then has nobody to hand it back to.
        var contract = signals.Single(s => s.Title == "Review the contract").WorkItemId!.Value;
        var noah = await _host.LoginAsync("noah@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await noah.PostAsJsonAsync($"/api/tasks/{contract}/cant-by-then", new { reason = "Busy" }, Ct)).StatusCode);

        // Someone edits the summary: Noah's item goes, the late meeting gets its summary.
        factory.Clock.Set(Nine.AddMinutes(10));
        _host.Fireflies.Meetings.Clear();
        _host.Fireflies.Meetings.Add(Meeting("m1", "Brightpath weekly", Nine.AddHours(-2), """
            **Maya Cohen**
            Send the renewal quote (11:11)
            Check SSO pricing (12:31)
            """));
        _host.Fireflies.Meetings.Add(Meeting("m2", "Late summary", Nine.AddHours(-1), "##### **Maya Cohen**\n\n- Book the venue (02:10)"));
        Assert.Null((await _host.App.Services.GetRequiredService<SyncService>().RunNowAsync(JobLease.SyncKey(connectionId), Ct)).Error);

        // The next read went back three days before the last one.
        Assert.Equal(Nine - FirefliesConnector.Revisit, _host.Fireflies.Reads.Last());
        signals = await SignalsAsync("Brightpath weekly", "Late summary");
        Assert.Equal(4, signals.Count); // The same words in the same meeting are the same item, in either layout.
        Assert.True(signals.Single(s => s.Title == "Review the contract").SuggestDone);
        Assert.Equal(mayaId, signals.Single(s => s.Title == "Book the venue").UserId);
    }

    [Fact]
    public async Task A_refused_key_marks_the_connection_for_attention()
    {
        factory.Clock.Set(Nine);
        var admin = await _host.AdminAsync();
        var saved = await admin.PutAsJsonAsync("/api/connections/fireflies", new { apiKey = FakeFireflies.GoodKey }, Ct);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();

        // The key is revoked in Fireflies after it was saved.
        await _host.AsOrgAsync(async (sp, db) =>
        {
            var protector = sp.GetRequiredService<Kept.Core.Security.ISecretProtector>();
            var c = await db.Connections.SingleAsync(x => x.Id == connectionId, Ct);
            c.CredentialsCiphertext = protector.Protect(new FirefliesSettings("revoked").ToJson());
        });
        Assert.NotNull((await _host.App.Services.GetRequiredService<SyncService>().RunNowAsync(JobLease.SyncKey(connectionId), Ct)).Error);
        var status = await _host.AsOrgAsync(async (_, db) => await db.Connections.Where(c => c.Id == connectionId).Select(c => c.Status).SingleAsync(Ct));
        Assert.Equal(ConnectionStatus.NeedsAttention, status);
    }

    [Fact]
    public async Task A_request_that_times_out_fails_its_job_and_the_runner_goes_on()
    {
        factory.Clock.Set(Nine);
        var admin = await _host.AdminAsync();
        var saved = await admin.PutAsJsonAsync("/api/connections/fireflies", new { apiKey = FakeFireflies.GoodKey }, Ct);
        var key = JobLease.SyncKey((await SourcesHost.Json(saved)).GetProperty("id").GetGuid());
        var sync = _host.App.Services.GetRequiredService<SyncService>();

        // What HttpClient throws on its own timeout: a cancellation, though nobody asked Kept to stop.
        _host.Fireflies.Fails = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.", new TimeoutException());
        try
        {
            Assert.Equal(new JobResult(true, nameof(TaskCanceledException)), await sync.RunNowAsync(key, Ct));
        }
        finally
        {
            _host.Fireflies.Fails = null;
        }

        // Its lease was given back, so it can run again at once.
        Assert.Equal(new JobResult(true, null), await sync.RunNowAsync(key, Ct));
    }

    [Fact]
    public async Task The_connection_feed_shows_every_item_and_where_it_landed()
    {
        factory.Clock.Set(Nine);
        var admin = await _host.AdminAsync();
        var (lior, liorId) = await _host.MemberAsync("lior.feed@example.com");
        await NameAsync(liorId, "Lior Feedman");
        _host.Fireflies.Meetings.Add(Meeting("feed1", "Pricing review", Nine.AddHours(-3), """
            ##### **Lior Feedman**

            - Draft the pricing page (04:10)

            ##### **Acme Partners**

            - Send the signed order form (09:12)
            """));
        var saved = await admin.PutAsJsonAsync("/api/connections/fireflies", new { apiKey = FakeFireflies.GoodKey }, Ct);
        var connectionId = (await SourcesHost.Json(saved)).GetProperty("id").GetGuid();
        Assert.Null((await _host.App.Services.GetRequiredService<SyncService>().RunNowAsync(JobLease.SyncKey(connectionId), Ct)).Error);

        // Admins only, and only an org connection: a member gets nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await lior.GetAsync($"/api/connections/{connectionId}/feed", Ct)).StatusCode);
        var feed = await admin.GetFromJsonAsync<JsonElement>($"/api/connections/{connectionId}/feed", Ct);

        // Lior's item: hers, waiting for her Accept, its time held in her plan; her load is beside her name.
        var item = feed.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "Draft the pricing page");
        Assert.Equal(liorId, item.GetProperty("personId").GetGuid());
        Assert.Equal("waiting", item.GetProperty("landing").GetString());
        Assert.Equal("Pricing review", item.GetProperty("channel").GetString());
        var work = item.GetProperty("work");
        Assert.True(work.GetProperty("awaitsAccept").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, work.GetProperty("plannedAt").ValueKind);
        Assert.Contains(feed.GetProperty("people").EnumerateArray(), p => p.GetProperty("id").GetGuid() == liorId && p.GetProperty("name").GetString() == "Lior Feedman");

        // The client's item went to no one, and is listed as skipped with who Fireflies said it was for.
        var skipped = feed.GetProperty("skipped").EnumerateArray().Single(s => s.GetProperty("title").GetString() == "Send the signed order form");
        Assert.Equal(("Acme Partners", "Pricing review"), (skipped.GetProperty("for").GetString(), skipped.GetProperty("channel").GetString()));

        // A later read of the same meeting replaces what it skipped there, rather than listing it twice.
        factory.Clock.Set(Nine.AddMinutes(10));
        Assert.Null((await _host.App.Services.GetRequiredService<SyncService>().RunNowAsync(JobLease.SyncKey(connectionId), Ct)).Error);
        feed = await admin.GetFromJsonAsync<JsonElement>($"/api/connections/{connectionId}/feed", Ct);
        Assert.Single(feed.GetProperty("skipped").EnumerateArray(), s => s.GetProperty("title").GetString() == "Send the signed order form");
    }
}

/// <summary>The pieces without a database: reading Fireflies' summaries and telling who an owner is.</summary>
public sealed class FirefliesActionItemsTests
{
    [Fact]
    public void Both_layouts_read_the_same_and_drop_the_timestamps()
    {
        var headed = FirefliesActionItems.Parse("##### **Ben Sutton**\n\n- Review Acme tickets with Nina (11:11)\n- Check SSO pricing (1:02:31)\n\n##### **Quillon Team**\n\n- Complete internal fixes (10:29)");
        var bold = FirefliesActionItems.Parse("**Ben Sutton**\nReview Acme tickets with Nina (11:11)\nCheck SSO pricing (1:02:31)\n**Quillon Team**\nComplete internal fixes (10:29)");
        ActionItem[] expected =
        [
            new("Ben Sutton", "Review Acme tickets with Nina"),
            new("Ben Sutton", "Check SSO pricing"),
            new("Quillon Team", "Complete internal fixes"),
        ];
        Assert.Equal(expected, headed);
        Assert.Equal(expected, bold);
        Assert.Empty(FirefliesActionItems.Parse(null));
        Assert.Empty(FirefliesActionItems.Parse("- An item before any owner (00:10)"));
        Assert.Equal(FirefliesConnector.ExternalId("m1", "Check SSO pricing"), FirefliesConnector.ExternalId("m1", "check  SSO pricing."));
    }

    [Fact]
    public void Owners_match_by_full_name_or_an_uncontested_first_name()
    {
        var maya = Guid.NewGuid();
        var ben = Guid.NewGuid();
        var dave = Guid.NewGuid();
        var team = new TeamNames([(maya, "Maya Cohen", "maya@acme.example"), (ben, "ben@acme.example", "ben@acme.example"), (dave, "Dave Cohen", "dave@acme.example")]);
        var none = new HashSet<string>();

        Assert.Equal(maya, team.Match("Maya Cohen", none));
        Assert.Equal(maya, team.Match("maya cohén", none));
        // Ben's Kept name is his email; his first name and surname still point to him, joined from Gmail or not.
        Assert.Equal(ben, team.Match("Ben Sutton", none));
        // Another Dave: the surname says so.
        Assert.Null(team.Match("Dave Long", none));
        // A first name alone only for someone who was in the meeting.
        Assert.Null(team.Match("Dave", none));
        Assert.Equal(dave, team.Match("Dave", new HashSet<string> { "dave@acme.example" }));
        Assert.Null(team.Match("Quillon Team", none));
    }
}
