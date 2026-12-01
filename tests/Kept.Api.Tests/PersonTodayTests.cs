using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kept.Api.Sources;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Planning;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>An admin's look at a person today (GET /api/people/{id}/today): who may see it, what it never shows, and last active.</summary>
public sealed class PersonTodayTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026, 9:00 in Malta (UTC+1).
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm) => new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private async Task<DateTimeOffset?> LastActiveAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        return await db.Users.Where(u => u.Id == userId).Select(u => u.LastActiveAt).SingleAsync(Ct);
    }

    [Fact]
    public async Task Only_an_admin_sees_a_person_s_today()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.today-auth@example.com");
        var tom = await factory.MemberAsync("tom.today-auth@example.com");

        // Oren manages Maya's team but isn't an admin.
        Guid orenId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var org = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.FirstAsync(Ct);
            var oren = new KeptUser { OrgId = org.Id, UserName = "oren.today@example.com", Email = "oren.today@example.com", DisplayName = "Oren", Language = "en", TimeZone = "Europe/Malta" };
            Assert.True((await users.CreateAsync(oren, TestPeople.Password)).Succeeded);
            await users.AddToRolesAsync(oren, [Roles.Manager, Roles.Member]);
            orenId = oren.Id;
        }

        var team = await (await dana.PostAsJsonAsync("/api/teams", new { name = "Today auth", managerId = orenId }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        (await dana.PutAsJsonAsync($"/api/teams/{team.GetProperty("id").GetGuid()}/members", new { userIds = new[] { maya.Id } }, Ct)).EnsureSuccessStatusCode();
        var orenClient = factory.CreateClient();
        (await orenClient.PostAsJsonAsync("/api/auth/login", new { email = "oren.today@example.com", password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, (await dana.GetAsync($"/api/people/{maya.Id}/today", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await orenClient.GetAsync($"/api/people/{maya.Id}/today", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tom.Client.GetAsync($"/api/people/{maya.Id}/today", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maya.Client.GetAsync($"/api/people/{maya.Id}/today", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dana.GetAsync($"/api/people/{Guid.NewGuid()}/today", Ct)).StatusCode);
    }

    [Fact]
    public async Task Shows_their_day_and_apps_with_sync_health_but_nothing_Kept_read()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.today-apps@example.com");
        var token = await maya.Client.TokenAsync();
        await factory.AsOrgAsync(async (db, org) =>
        {
            var gmail = new Connection { OrgId = org, Provider = Providers.Gmail, Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "maya@home.example", Label = "Personal", Private = true, ConnectedAt = NineLocal.AddDays(-10), LastSyncedAt = NineLocal.AddMinutes(-20) };
            var calendar = new Connection { OrgId = org, Provider = Providers.GoogleCalendar, Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "maya@home.example", Status = ConnectionStatus.NeedsAttention, ConnectedAt = NineLocal.AddDays(-10) };
            var slack = new Connection { OrgId = org, Provider = "slack", Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "Acme workspace", ConnectedAt = NineLocal.AddDays(-2), LastSyncedAt = NineLocal.AddHours(-3) };
            var gone = new Connection { OrgId = org, Provider = "github", Scope = ConnectionScope.User, UserId = maya.Id, ConnectedById = maya.Id, DisplayName = "maya-gh", Status = ConnectionStatus.Disconnected };
            db.Connections.AddRange(gmail, calendar, slack, gone);
            db.JobLeases.Add(new JobLease { Key = JobLease.SyncKey(slack.Id), OrgId = org, ConnectionId = slack.Id, LastError = "channel #salary-review: Budget cuts", Failures = 2 });
            db.CalendarEvents.Add(new CalendarEvent { OrgId = org, UserId = maya.Id, Title = "Doctor appointment", Start = Local("10:00"), End = Local("11:00") });
            db.WorkItems.Add(new WorkItem { OrgId = org, OwnerId = maya.Id, CreatedById = maya.Id, Title = "Secret side project", EffortSeconds = 3600, Private = true });
            await Task.CompletedTask;
        });
        (await dana.PostAsJsonAsync("/api/tasks", new { title = "Renewal plan · Ostra", ownerId = maya.Id, effortSeconds = 3600 }, Ct)).EnsureSuccessStatusCode();

        var body = await dana.GetStringAsync($"/api/people/{maya.Id}/today", Ct);
        foreach (var secret in new[] { "maya@home.example", "Personal", "Acme workspace", "salary", "Budget", "Doctor", "Secret side project", token })
        {
            Assert.False(body.Contains(secret, StringComparison.OrdinalIgnoreCase), $"leaked {secret}");
        }

        var today = JsonDocument.Parse(body).RootElement;
        Assert.Equal("2026-12-03", today.GetProperty("day").GetProperty("date").GetString());
        var items = today.GetProperty("day").GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "task" && i.GetProperty("title").GetString() == "Renewal plan · Ostra");
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "busy" && i.GetProperty("start").GetDateTimeOffset() <= Local("10:00") && i.GetProperty("end").GetDateTimeOffset() >= Local("11:00"));

        var apps = today.GetProperty("apps").EnumerateArray().ToList();
        var health = apps.Where(a => a.GetProperty("kind").GetString() == "source").ToDictionary(a => a.GetProperty("provider").GetString()!, a => a.GetProperty("health").GetString());
        Assert.Equal(new Dictionary<string, string?> { [Providers.Gmail] = "ok", [Providers.GoogleCalendar] = "reconnect", ["slack"] = "failing" }, health);
        var gmailApp = apps.Single(a => a.GetProperty("provider").GetString() == Providers.Gmail);
        Assert.Equal(NineLocal.AddMinutes(-20), gmailApp.GetProperty("lastSyncAt").GetDateTimeOffset());
        Assert.Equal("Gmail", gmailApp.GetProperty("name").GetProperty("en").GetString());
        var chatbot = Assert.Single(apps, a => a.GetProperty("kind").GetString() == "chatbot");
        Assert.Equal(JsonValueKind.Null, chatbot.GetProperty("health").ValueKind);
    }

    [Fact]
    public async Task Last_active_comes_from_sign_in_and_signed_in_calls_written_at_most_every_five_minutes()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var (maya, mayaId) = await factory.MemberAsync("maya.today-active@example.com");
        // Signing in counts.
        Assert.Equal(NineLocal, await LastActiveAsync(mayaId));
        var seen = await dana.GetFromJsonAsync<JsonElement>($"/api/people/{mayaId}/today", Ct);
        Assert.Equal(NineLocal, seen.GetProperty("lastActiveAt").GetDateTimeOffset());

        // A call two minutes later isn't written: within five minutes, nothing changes.
        factory.Clock.Set(NineLocal.AddMinutes(2));
        (await maya.GetAsync("/api/me", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(NineLocal, await LastActiveAsync(mayaId));

        factory.Clock.Set(NineLocal.AddMinutes(6));
        (await maya.GetAsync("/api/me", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(NineLocal.AddMinutes(6), await LastActiveAsync(mayaId));

        // A chatbot's call with their token counts too.
        var token = await maya.TokenAsync();
        factory.Clock.Set(NineLocal.AddMinutes(20));
        var bot = factory.CreateClient();
        bot.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        bot.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        bot.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
        await bot.PostAsync("/mcp", new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(NineLocal.AddMinutes(20), await LastActiveAsync(mayaId));

        // Someone never seen has none.
        var (_, tomId) = await factory.MemberAsync("tom.today-never@example.com");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Users.Where(u => u.Id == tomId).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastActiveAt, (DateTimeOffset?)null), Ct);
        }

        Assert.Equal(JsonValueKind.Null, (await dana.GetFromJsonAsync<JsonElement>($"/api/people/{tomId}/today", Ct)).GetProperty("lastActiveAt").ValueKind);
    }
}
