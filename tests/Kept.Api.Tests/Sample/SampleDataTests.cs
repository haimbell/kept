using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sample;
using Kept.Api.Sources.Sync;
using Kept.Api.Tests.Sources;
using Kept.Core.Calendar;
using Kept.Core.Intake;
using Kept.Core.People;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sample;

/// <summary>
/// "Try with sample data" for a person who works Sunday to Thursday in Jerusalem: one click connects sample sources,
/// their items come in through the real intake on her own working day, later syncs bring more and resolve some, and
/// nothing comes on her day off.
/// </summary>
public sealed class SampleDataTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SourcesHost _host = SourcesHost.For(factory);

    /// <summary>Sunday 6 December 2026 in Jerusalem (UTC+2).</summary>
    private static DateTimeOffset Local(int hour, int minute = 0) => new DateTimeOffset(2026, 12, 6, hour, minute, 0, TimeSpan.FromHours(2)).ToUniversalTime();

    [Fact]
    public async Task Connecting_sample_data_fills_a_sunday_to_thursday_day_in_jerusalem_through_intake_and_later_syncs_add_and_resolve()
    {
        factory.Clock.Set(Local(9, 30));
        await _host.AdminAsync();
        var (maya, mayaId) = await _host.MemberAsync("maya@example.com");
        await SampleTestKit.JerusalemWeekAsync(_host, mayaId);

        var started = await maya.PostAsync("/api/sample-data", null, Ct);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var status = await SourcesHost.Json(started);
        Assert.True(status.GetProperty("on").GetBoolean());
        Assert.Equal(["github", "gmail", "google-calendar", "slack", "twenty"], status.GetProperty("providers").EnumerateArray().Select(p => p.GetString()).Order());

        var person = await _host.AsOrgAsync(async (sp, _) => await sp.GetRequiredService<SampleSync>().PersonAsync(mayaId, Ct));
        Assert.Equal("Asia/Jerusalem", person.Zone.Id);
        Assert.Equal(5, person.Periods.Select(p => p.Day).Distinct().Count());
        Assert.DoesNotContain(person.Periods, p => p.Day is DayOfWeek.Friday or DayOfWeek.Saturday);

        await _host.AsOrgAsync(async (_, db) =>
        {
            var connections = await db.Connections.Where(c => c.IsSample).ToListAsync(Ct);
            Assert.Equal(5, connections.Count);
            Assert.All(connections, c => Assert.NotNull(c.LastSyncedAt));

            // Mail, Slack and GitHub came in through intake, for her, and only what has happened by now.
            var signals = await db.IncomingSignals.Where(s => s.UserId == mayaId).ToListAsync(Ct);
            Assert.Contains(signals, s => s.Provider == "gmail");
            Assert.Contains(signals, s => s.Provider == "slack");
            Assert.Contains(signals, s => s.Provider == "github");
            Assert.All(signals.Where(s => s.Kind != SignalKind.Meeting), s => Assert.True(s.OccurredAt <= Local(9, 30)));
            Assert.Contains(signals, s => s.Kind == SignalKind.Meeting && s.Provider == "google-calendar");
            Assert.All(signals.Where(s => s.Url is not null), s => Assert.StartsWith("https://sample.kept.invalid/", s.Url));
            Assert.All(signals, s => Assert.NotEqual(IntakeOutcome.Pending, s.Outcome));

            // A key client's email went to the key-client response policy, and is on her plan with its clock.
            var keyClient = signals.Where(s => s.Provider == "gmail" && s.Rule == "policy").ToList();
            Assert.NotEmpty(keyClient);
            var policyTask = await db.WorkItems.SingleAsync(w => w.Id == keyClient[0].WorkItemId, Ct);
            Assert.Equal((mayaId, WorkStatus.Open), (policyTask.OwnerId, policyTask.Status));
            Assert.NotNull(policyTask.TargetAt);
            Assert.NotEmpty(await db.TriggerEvents.Where(t => t.ClientTier == "Key").ToListAsync(Ct));

            // The bot in #eng was left out of the plan.
            Assert.DoesNotContain(signals, s => s.ActorBot && s.Outcome == IntakeOutcome.Created);

            // Meetings on her calendar: a stand-up each working day at 09:30 her time, none on Friday or Saturday.
            var meetings = await db.CalendarEvents.Where(e => e.UserId == mayaId).ToListAsync(Ct);
            Assert.Contains(meetings, e => e.Title == "Team stand-up" && e.Start == Local(9, 30));
            Assert.DoesNotContain(meetings, e => TimeZoneInfo.ConvertTime(e.Start, person.Zone).DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday);
            Assert.All(meetings, e => Assert.Equal(CalendarEventKind.Meeting, e.Kind));

            // The sample CRM: tiered client companies she owns, plus contacts.
            var crm = await db.CrmRecords.ToListAsync(Ct);
            Assert.Equal(8, crm.Count(r => r.Kind == Kept.Core.Integrations.CrmRecordKind.Company));
            Assert.Contains(crm, r => r.Tier == "Key" && r.OwnerUserId == mayaId);
        });

        // Badges: the connections and the sources status say Sample.
        var mine = (await maya.GetFromJsonAsync<JsonElement>("/api/connections", Ct)).GetProperty("mine").EnumerateArray().ToList();
        Assert.Equal(4, mine.Count);
        Assert.All(mine, c => Assert.True(c.GetProperty("sample").GetBoolean()));
        var sources = (await maya.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct)).GetProperty("sources").EnumerateArray();
        Assert.True(sources.Single(s => s.GetProperty("provider").GetString() == "gmail").GetProperty("sample").GetBoolean());

        // Later in the day the next syncs bring the rest of the day and resolve what was done in the source.
        var before = await CountAsync(mayaId);
        var sync = _host.App.Services.GetRequiredService<SyncService>();
        factory.Clock.Set(Local(17, 30));
        await sync.RunDueAsync(Ct);
        var after = await CountAsync(mayaId);
        Assert.True(after > before, $"Expected more signals after the later sync ({before} → {after}).");

        var today = SampleDay.For(person, new DateOnly(2026, 12, 6));
        var resolvedLater = today.Slack.Concat(today.GitHub)
            .Where(s => s.Signal.OccurredAt <= Local(9, 30) && s.ResolvedAt is { } r && r > Local(9, 30) && r <= Local(17, 30))
            .Select(s => s.Signal.ExternalId).ToList();
        await _host.AsOrgAsync(async (_, db) =>
        {
            var resolved = await db.IncomingSignals.Where(s => s.UserId == mayaId && resolvedLater.Contains(s.ExternalId)).ToListAsync(Ct);
            Assert.Equal(resolvedLater.Count, resolved.Count);
            Assert.All(resolved, s => Assert.True(s.ResolvedInSource));
            // Every Slack and GitHub item of the day has arrived by the end of it.
            var ids = today.Slack.Concat(today.GitHub).Select(x => x.Signal.ExternalId).ToList();
            Assert.Equal(ids.Count, await db.IncomingSignals.CountAsync(x => x.UserId == mayaId && ids.Contains(x.ExternalId), Ct));
        });
    }

    [Fact]
    public void The_generator_is_deterministic_timed_to_working_hours_and_quiet_on_days_off()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
        var person = new SamplePerson(Guid.Parse("0190c0de-0000-7000-8000-000000000001"), "maya@example.com", "Maya", zone, WorkingPeriod.DefaultWeek("Asia/Jerusalem"));

        var sunday = SampleDay.For(person, new DateOnly(2026, 12, 6));
        var again = SampleDay.For(person, new DateOnly(2026, 12, 6));
        Assert.Equal(sunday.Mail.Select(m => (m.ThreadId, m.Subject, m.At)), again.Mail.Select(m => (m.ThreadId, m.Subject, m.At)));
        Assert.InRange(sunday.Mail.Count, 5, 7);
        Assert.Contains(sunday.Mail, m => m.Company.Tier == "Key");
        Assert.NotEmpty(sunday.Meetings);
        Assert.NotEmpty(sunday.Slack);
        Assert.NotEmpty(sunday.GitHub);

        // Meetings sit inside her day and never overlap.
        var start = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.FromHours(2));
        Assert.All(sunday.Meetings, m => Assert.InRange(m.Start, start, start.AddHours(8)));
        var ordered = sunday.Meetings.OrderBy(m => m.Start).ToList();
        Assert.All(ordered.Zip(ordered.Skip(1)), p => Assert.True(p.First.End <= p.Second.Start));

        // A morning batch is waiting at the start of the day; more comes through it.
        Assert.Contains(sunday.Mail, m => m.At < start);
        Assert.Contains(sunday.Mail, m => m.At > start);

        // Friday and Saturday are her weekend.
        Assert.Empty(SampleDay.For(person, new DateOnly(2026, 12, 11)).Mail);
        Assert.Empty(SampleDay.For(person, new DateOnly(2026, 12, 12)).Meetings);
        // On Saturday the latest working day is Thursday.
        Assert.Equal(new DateOnly(2026, 12, 10), SampleDay.Recent(person, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(2)))[0].Day);

        // Every link is clearly sample, and ids are unique to her.
        Assert.All(sunday.Slack.Concat(sunday.GitHub), s => Assert.StartsWith("https://sample.kept.invalid/", s.Signal.Url));
        Assert.All(sunday.Mail, m => Assert.Contains(person.Tag, m.ThreadId));
    }

    private Task<int> CountAsync(Guid userId) => _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.CountAsync(s => s.UserId == userId, Ct));
}

internal static class SampleTestKit
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Jerusalem time, Sunday to Thursday, 09:00–17:00.</summary>
    public static Task JerusalemWeekAsync(SourcesHost host, Guid userId) => host.AsOrgAsync(async (_, db) =>
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, Ct);
        user.TimeZone = "Asia/Jerusalem";
        db.WorkingHours.Add(new WorkingHours { UserId = userId, Periods = WorkingPeriod.DefaultWeek("Asia/Jerusalem") });
    });
}
