using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Tests.Sources;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sample;

/// <summary>
/// "Remove sample data" deletes exactly what the sample sources made, and nothing the person made or set; a real
/// source connected beside a sample one is kept apart, and the sample one can go on its own.
/// </summary>
public sealed class SampleRemoveTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private static DateTimeOffset Local(int hour) => new DateTimeOffset(2026, 12, 7, hour, 0, 0, TimeSpan.FromHours(2)).ToUniversalTime();

    private sealed record Snapshot(int Connections, int Signals, int Tasks, int Events, int Crm, int Alerts, int Triggers, int Blocks, int Policies, int Hours, int Rules);

    private Task<Snapshot> SnapshotAsync() => _host.AsOrgAsync(async (_, db) => new Snapshot(
        await db.Connections.CountAsync(Ct), await db.IncomingSignals.CountAsync(Ct), await db.WorkItems.CountAsync(Ct), await db.CalendarEvents.CountAsync(Ct),
        await db.CrmRecords.CountAsync(Ct), await db.Alerts.CountAsync(Ct), await db.TriggerEvents.CountAsync(Ct), await db.ScheduledBlocks.CountAsync(Ct),
        await db.ResponsePolicies.CountAsync(Ct), await db.WorkingHours.CountAsync(Ct), await db.ClientTierRules.CountAsync(Ct)));

    [Fact]
    public async Task Removing_sample_data_deletes_exactly_the_sample_rows_and_keeps_the_persons_own_work_and_settings()
    {
        factory.Clock.Set(Local(8));
        var admin = await _host.AdminAsync();
        var (maya, mayaId) = await _host.MemberAsync("maya@example.com");
        await SampleTestKit.JerusalemWeekAsync(_host, mayaId);

        // Her own task and an admin's tier rule exist before sample data.
        var own = await maya.PostAsJsonAsync("/api/tasks", new { title = "Write the quarterly plan", effortSeconds = 3600 }, Ct);
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        var ownId = (await SourcesHost.Json(own)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/client-tiers", new { pattern = "acme.example", tier = "Key" }, Ct)).StatusCode);
        var before = await SnapshotAsync();

        // Through the day: sample data on, synced at the start and again in the afternoon.
        Assert.Equal(HttpStatusCode.OK, (await maya.PostAsync("/api/sample-data", null, Ct)).StatusCode);
        factory.Clock.Set(Local(15));
        await _host.App.Services.GetRequiredService<Kept.Api.Sources.Sync.SyncService>().RunDueAsync(Ct);
        var during = await SnapshotAsync();
        Assert.True(during.Signals > 0 && during.Tasks > before.Tasks && during.Events > 0 && during.Crm > 0 && during.Alerts > 0 && during.Triggers > 0);

        // Check-ins about a sample task ("starting now?"), or with one next ("running over?"), and their notifications.
        var checkIns = await _host.AsOrgAsync(async (_, db) =>
        {
            var sampleTask = await db.IncomingSignals.Where(s => s.UserId == mayaId && s.WorkItemId != null).Select(s => s.WorkItemId!.Value).FirstAsync(Ct);
            var now = factory.Clock.GetUtcNow();
            var about = new Kept.Core.Notifications.CheckIn { UserId = mayaId, Kind = Kept.Core.Notifications.CheckInKind.Start, Key = "start:sample", WorkItemId = sampleTask,
                BlockStart = now, BlockEnd = now.AddHours(1), CreatedAt = now, ExpiresAt = now.AddHours(1) };
            var next = new Kept.Core.Notifications.CheckIn { UserId = mayaId, Kind = Kept.Core.Notifications.CheckInKind.Late, Key = "late:own", WorkItemId = ownId,
                NextWorkItemId = sampleTask, BlockStart = now, BlockEnd = now.AddHours(1), CreatedAt = now, ExpiresAt = now.AddHours(1) };
            db.CheckIns.AddRange(about, next);
            foreach (var c in new[] { about, next })
            {
                db.Notifications.Add(new Kept.Core.Notifications.Notification { UserId = mayaId, Type = Kept.Core.Notifications.NotificationType.CheckIn,
                    Key = $"checkin:{c.Id}", Title = "Starting now?", Body = "", Url = "/today", At = now, CreatedAt = now });
            }

            return new[] { about.Id, next.Id };
        });

        // The confirmation lists what goes.
        var preview = await maya.GetFromJsonAsync<JsonElement>("/api/sample-data/preview", Ct);
        Assert.Equal(5, preview.GetProperty("connections").GetInt32());
        Assert.Equal(during.Signals, preview.GetProperty("signals").GetInt32());
        Assert.Equal(during.Tasks - before.Tasks, preview.GetProperty("tasks").GetInt32());
        Assert.Equal(during.Events, preview.GetProperty("meetings").GetInt32());
        Assert.Equal(during.Crm, preview.GetProperty("clients").GetInt32());
        Assert.True(preview.GetProperty("alerts").GetInt32() > 0);

        var removed = await maya.DeleteAsync("/api/sample-data", Ct);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(preview.GetRawText(), (await SourcesHost.Json(removed)).GetRawText());

        // Back to exactly what was there: her task (and its plan), the policies, her hours, the rule.
        var after = await SnapshotAsync();
        Assert.Equal(before with { Blocks = after.Blocks }, after);
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.False(await db.Connections.AnyAsync(c => c.IsSample, Ct));
            Assert.Equal(WorkStatus.Open, (await db.WorkItems.SingleAsync(w => w.Id == ownId, Ct)).Status);
            Assert.False(await db.WorkItemSources.AnyAsync(Ct));
            Assert.False(await db.TriggerThreads.AnyAsync(Ct));
            Assert.False(await db.SearchDocuments.AnyAsync(d => d.EntityType == Kept.Core.Search.SearchEntity.Task && d.EntityId != ownId
                && !db.WorkItems.Any(w => w.Id == d.EntityId), Ct));
            Assert.False(await db.CheckIns.AnyAsync(c => checkIns.Contains(c.Id), Ct));
            Assert.False(await db.Notifications.AnyAsync(n => n.Key.StartsWith("checkin:"), Ct));
            Assert.Equal("Asia/Jerusalem", (await db.Users.SingleAsync(u => u.Id == mayaId, Ct)).TimeZone);
        });
        Assert.False((await maya.GetFromJsonAsync<JsonElement>("/api/sample-data", Ct)).GetProperty("on").GetBoolean());
    }
}

/// <summary>A real source beside a sample one (its own database: the shared sample CRM must not leak between tests).</summary>
public sealed class SampleBesideRealTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private static DateTimeOffset Local(int hour, int minute = 0) => new DateTimeOffset(2026, 12, 7, hour, minute, 0, TimeSpan.FromHours(2)).ToUniversalTime();

    [Fact]
    public async Task A_real_source_connected_beside_a_sample_one_stays_apart_and_the_sample_one_can_go_alone()
    {
        // Just after her day starts: the morning batch is in and nothing has been answered yet.
        factory.Clock.Set(Local(9, 5));
        var (noa, noaId) = await _host.MemberAsync("noa@example.com");
        await SampleTestKit.JerusalemWeekAsync(_host, noaId);
        Assert.Equal(HttpStatusCode.OK, (await noa.PostAsync("/api/sample-data", null, Ct)).StatusCode);

        // Connecting her real Gmail makes a second connection; it doesn't take over the sample one.
        Assert.Equal("/settings/connections?connected=gmail", (await _host.ConnectGoogleAsync(noa, "gmail", "noa.real@example.com")).Headers.Location?.ToString());
        var gmail = await _host.AsOrgAsync(async (_, db) => await db.Connections.Where(c => c.UserId == noaId && c.Provider == "gmail").ToListAsync(Ct));
        Assert.Equal([false, true], gmail.Select(c => c.IsSample).Order());

        // Kept offers to remove the sample one: the status says so, and Sources shows the real one with the sample beside it.
        var status = await noa.GetFromJsonAsync<JsonElement>("/api/sample-data", Ct);
        Assert.Equal(["gmail"], status.GetProperty("replaced").EnumerateArray().Select(p => p.GetString()));
        var source = (await noa.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct)).GetProperty("sources").EnumerateArray()
            .Single(s => s.GetProperty("provider").GetString() == "gmail");
        Assert.False(source.GetProperty("sample").GetBoolean());
        Assert.Equal(gmail.Single(c => c.IsSample).Id, source.GetProperty("sampleConnectionId").GetGuid());
        // Two accounts: her real one (labelled from its address) and the sample one, labelled Sample, each its own.
        var accounts = source.GetProperty("accounts").EnumerateArray()
            .Select(a => (a.GetProperty("displayName").GetString(), a.GetProperty("label").GetString(), a.GetProperty("sample").GetBoolean())).ToList();
        Assert.Equal([("noa.real@example.com", "Work", false), ("Sample mailbox", "Sample", true)], accounts.OrderBy(a => a.Item3).ToList());

        // Marking the sample account Private changes the sample calendar with it, and never her real account.
        var sampleGmail = gmail.Single(c => c.IsSample).Id;
        Assert.Equal(HttpStatusCode.OK, (await noa.PatchAsJsonAsync($"/api/connections/{sampleGmail}", new { @private = true }, Ct)).StatusCode);
        await _host.AsOrgAsync(async (_, db) =>
        {
            var google = await db.Connections.Where(c => c.UserId == noaId && (c.Provider == "gmail" || c.Provider == "google-calendar")).ToListAsync(Ct);
            Assert.All(google.Where(c => c.IsSample), c => Assert.True(c.Private));
            Assert.All(google.Where(c => !c.IsSample), c => Assert.False(c.Private));
            // Work the sample mailbox created follows the switch: privacy rules apply to sample work too.
            var created = await db.IncomingSignals.Where(s => s.ConnectionId == sampleGmail && s.Outcome == Kept.Core.Intake.IntakeOutcome.Created && s.WorkItemId != null)
                .Select(s => s.WorkItemId!.Value).ToListAsync(Ct);
            Assert.All(await db.WorkItems.Where(w => created.Contains(w.Id)).ToListAsync(Ct), w => Assert.True(w.Private));
        });

        var signalsBefore = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.CountAsync(s => s.UserId == noaId && s.Provider != "gmail", Ct));
        var removed = await SourcesHost.Json(await noa.DeleteAsync("/api/sample-data?provider=gmail", Ct));
        Assert.Equal(1, removed.GetProperty("connections").GetInt32());
        await _host.AsOrgAsync(async (_, db) =>
        {
            var left = await db.Connections.Where(c => c.UserId == noaId).ToListAsync(Ct);
            Assert.Single(left, c => c.Provider == "gmail" && !c.IsSample);
            Assert.Equal(3, left.Count(c => c.IsSample));
            Assert.Equal(signalsBefore, await db.IncomingSignals.CountAsync(s => s.UserId == noaId && s.Provider != "gmail", Ct));
            Assert.False(await db.IncomingSignals.AnyAsync(s => s.UserId == noaId && s.Provider == "gmail", Ct));
            // The shared sample CRM stays while she still has sample sources.
            Assert.True(await db.Connections.AnyAsync(c => c.IsSample && c.Provider == "twenty", Ct));
        });

        // Disconnecting a sample source from its drawer cleans up the same way: its tasks go too.
        var slack = await _host.AsOrgAsync(async (_, db) => await db.Connections.SingleAsync(c => c.UserId == noaId && c.Provider == "slack", Ct));
        var slackTasks = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.Where(s => s.ConnectionId == slack.Id && s.WorkItemId != null).Select(s => s.WorkItemId!.Value).ToListAsync(Ct));
        Assert.NotEmpty(slackTasks);
        Assert.Equal(HttpStatusCode.NoContent, (await noa.DeleteAsync($"/api/connections/{slack.Id}", Ct)).StatusCode);
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.False(await db.Connections.AnyAsync(c => c.Id == slack.Id, Ct));
            Assert.False(await db.WorkItems.AnyAsync(w => slackTasks.Contains(w.Id), Ct));
        });
    }
}
