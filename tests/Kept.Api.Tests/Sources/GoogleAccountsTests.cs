using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Policies;
using Kept.Core.Alerts;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Policies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Sources;

/// <summary>
/// Several Google accounts per person (work and personal): matched by account, each labelled, both synced; a Private
/// account's work is the owner's alone; and a grant Google ended shows "Reconnect" on that account.
/// </summary>
public sealed class GoogleAccountsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset L(int day, string hhmm) =>
        new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm)).ToUniversalTime();

    private readonly SourcesHost _host = SourcesHost.For(factory);

    private Task<List<Connection>> ConnectionsAsync(Guid userId, string provider) =>
        _host.AsOrgAsync(async (_, db) => await db.Connections.AsNoTracking().Where(c => c.UserId == userId && c.Provider == provider).OrderBy(c => c.ConnectedAt).ThenBy(c => c.DisplayName).ToListAsync(Ct));

    private static async Task<string?> SyncAsync(HttpClient client, Guid connectionId)
    {
        var response = await client.PostAsync($"/api/connections/{connectionId}/sync", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await SourcesHost.Json(response)).GetProperty("error").GetString();
    }

    private async Task PoliciesAsync()
    {
        await factory.ManagerAsync();
        await _host.AsOrgAsync(async (_, db) =>
        {
            if (await db.ResponsePolicies.AnyAsync(p => p.Name == "Client email · key accounts", Ct)) return;
            db.ClientTierRules.Add(new ClientTierRule { Pattern = "brightpath.example", Tier = "Key account" });
            db.ResponsePolicies.Add(new ResponsePolicy { Name = "Client email · key accounts", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, ClientTier = "Key account", Assignment = AssignmentStrategy.CrmOwner, TargetMinutes = 60, DeadlineMinutes = 240, TaskEffortSeconds = 1200, TaskMinBlockMinutes = 20 });
        });
    }

    [Fact]
    public async Task A_second_account_is_its_own_connection_and_only_the_same_account_is_overwritten()
    {
        factory.Clock.Set(L(3, "09:00"));
        var maya = await _host.MemberAsync("maya.accounts@example.com");
        const string work = "maya.accounts@example.com";
        const string personal = "maya.accounts@gmail.com";

        Assert.Equal("/settings/connections?connected=gmail", (await _host.ConnectGoogleAsync(maya.Client, "gmail", work)).Headers.Location?.ToString());
        Assert.Equal(work, _host.Google.LoginHints.Last());
        // "Add another account" opens Google's chooser instead of signing in to the Kept email again.
        Assert.Equal("/settings/connections?connected=gmail", (await _host.ConnectGoogleAsync(maya.Client, "gmail", personal, another: true)).Headers.Location?.ToString());
        Assert.Null(_host.Google.LoginHints.Last());

        var gmail = await ConnectionsAsync(maya.Id, "gmail");
        Assert.Equal([(work, "Work", false), (personal, "Personal", true)], gmail.Select(c => (c.DisplayName, c.Label, c.Private)));

        // Reconnecting the personal account replaces its tokens; the work one is untouched and no third appears.
        var workCipher = gmail[0].CredentialsCiphertext;
        await _host.ConnectGoogleAsync(maya.Client, "gmail", personal, reconnect: personal);
        Assert.Equal(personal, _host.Google.LoginHints.Last());
        var again = await ConnectionsAsync(maya.Id, "gmail");
        Assert.Equal(gmail.Select(c => c.Id), again.Select(c => c.Id));
        Assert.Equal(workCipher, again[0].CredentialsCiphertext);

        // The personal account's calendar takes the label and privacy the account already has.
        await _host.ConnectGoogleAsync(maya.Client, "calendar", personal, another: true);
        var calendar = Assert.Single(await ConnectionsAsync(maya.Id, "google-calendar"));
        Assert.Equal((personal, "Personal", true), (calendar.DisplayName, calendar.Label, calendar.Private));

        // Both accounts are in the sources status, each with its own label.
        var status = await maya.Client.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        var accounts = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "gmail").GetProperty("accounts").EnumerateArray().ToList();
        Assert.Equal(["Work", "Personal"], accounts.Select(a => a.GetProperty("label").GetString()));

        // Renaming the account renames its Gmail and Calendar together; nobody else can.
        var rename = await maya.Client.PatchAsJsonAsync($"/api/connections/{gmail[1].Id}", new { label = "  Home  " }, Ct);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        Assert.Equal("Home", (await ConnectionsAsync(maya.Id, "google-calendar")).Single().Label);
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.Client.PatchAsJsonAsync($"/api/connections/{gmail[1].Id}", new { label = " " }, Ct)).StatusCode);
        var admin = await _host.AdminAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PatchAsJsonAsync($"/api/connections/{gmail[1].Id}", new { @private = false }, Ct)).StatusCode);

        // Disconnecting one account leaves the other.
        Assert.Equal(HttpStatusCode.NoContent, (await maya.Client.DeleteAsync($"/api/connections/{gmail[1].Id}", Ct)).StatusCode);
        Assert.Equal([work], (await ConnectionsAsync(maya.Id, "gmail")).Select(c => c.DisplayName));
    }

    [Fact]
    public async Task Both_mailboxes_sync_and_the_private_one_is_only_busy_time_to_the_manager()
    {
        factory.Clock.Set(L(3, "11:00"));
        await PoliciesAsync();
        var maya = await _host.MemberAsync("maya.private@example.com");
        const string work = "maya.private@example.com";
        const string personal = "maya.private@gmail.com";
        _host.Google.AddMessage(work, "w-adele", "Adèle Martin <adele@brightpath.example>", work, L(3, "10:30"), "Renewal paperwork", "<adele-work@brightpath.example>");
        _host.Google.AddMessage(personal, "p-bruno", "Bruno Costa <bruno@brightpath.example>", personal, L(3, "10:40"), "Kitchen renovation quote", "<bruno-home@brightpath.example>");
        // The same message in both accounts (the work mailbox forwards to the personal one): one signal, kept as work.
        _host.Google.AddMessage(work, "w-chloe", "Chloé Roux <chloe@brightpath.example>", work, L(3, "10:45"), "Invoice question", "<chloe-1@brightpath.example>");
        _host.Google.AddMessage(personal, "p-chloe", "Chloé Roux <chloe@brightpath.example>", personal, L(3, "10:45"), "Invoice question", "<chloe-1@brightpath.example>");

        await _host.ConnectGoogleAsync(maya.Client, "gmail", work);
        await _host.ConnectGoogleAsync(maya.Client, "gmail", personal, another: true);
        var (workBox, personalBox) = (await ConnectionsAsync(maya.Id, "gmail")) switch { var l => (l.Single(c => c.DisplayName == work), l.Single(c => c.DisplayName == personal)) };
        // The personal one first, so the forwarded copy is first seen there.
        Assert.Null(await SyncAsync(maya.Client, personalBox.Id));
        Assert.Null(await SyncAsync(maya.Client, workBox.Id));
        Assert.Contains(_host.Google.Reads, r => r == $"{work}:w-adele");
        Assert.Contains(_host.Google.Reads, r => r == $"{personal}:p-bruno");

        var (adele, bruno, chloe, chloeSignals) = await _host.AsOrgAsync(async (_, db) =>
        {
            async Task<Kept.Core.Planning.WorkItem> TaskOf(string messageId) =>
                await db.WorkItems.AsNoTracking().SingleAsync(w => db.TriggerEvents.Any(t => t.Id == w.TriggerEventId && t.ExternalId == messageId), Ct);
            var signals = await db.IncomingSignals.AsNoTracking().Where(s => s.ExternalId == "<chloe-1@brightpath.example>").ToListAsync(Ct);
            return (await TaskOf("<adele-work@brightpath.example>"), await TaskOf("<bruno-home@brightpath.example>"), await TaskOf("<chloe-1@brightpath.example>"), signals);
        });
        Assert.Equal((maya.Id, false), (adele.OwnerId, adele.Private));
        Assert.Equal((maya.Id, true, "Reply to Bruno · Brightpath"), (bruno.OwnerId, bruno.Private, bruno.Title));
        var chloeSignal = Assert.Single(chloeSignals);
        Assert.Equal(workBox.Id, chloeSignal.ConnectionId);
        Assert.False(chloe.Private);

        // The owner sees her private task in full.
        Assert.Equal("Reply to Bruno · Brightpath", (await maya.Client.GetFromJsonAsync<JsonElement>($"/api/tasks/{bruno.Id}", Ct)).GetProperty("title").GetString());
        Assert.Contains("Bruno", await maya.Client.GetStringAsync("/api/search?q=Bruno", Ct));

        // The manager: not in everyone's tasks, not by id, not in search.
        var manager = await _host.AdminAsync();
        var all = await manager.GetStringAsync("/api/tasks?scope=all", Ct);
        Assert.Contains(adele.Id.ToString(), all);
        Assert.DoesNotContain("Bruno", all);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/tasks/{bruno.Id}", Ct)).StatusCode);
        var search = await manager.GetFromJsonAsync<JsonElement>("/api/search?q=Bruno", Ct);
        Assert.Empty(search.GetProperty("hits").EnumerateArray());

        // Past the deadline: the work task's miss reaches the manager; the private one tells only Maya.
        factory.Clock.Set(L(3, "16:30"));
        await _host.AsOrgAsync(async (sp, _) => await sp.GetRequiredService<EscalationService>().TickAsync(Ct));
        var managerId = await _host.AsOrgAsync(async (_, db) => await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct));
        var alerts = await _host.AsOrgAsync(async (_, db) => await db.Alerts.AsNoTracking().Where(a => a.Kind == AlertKind.Missed).ToListAsync(Ct));
        Assert.Contains(alerts, a => a.UserId == managerId && a.WorkItemId == adele.Id);
        Assert.DoesNotContain(alerts, a => a.UserId != maya.Id && a.WorkItemId == bruno.Id);
        Assert.Contains(alerts, a => a.UserId == maya.Id && a.WorkItemId == bruno.Id && a.Text == "Reply to Bruno · Brightpath");
        Assert.DoesNotContain("Bruno", await manager.GetStringAsync("/api/alerts", Ct));

        // Turning Private off makes the account's work ordinary work again.
        Assert.Equal(HttpStatusCode.OK, (await maya.Client.PatchAsJsonAsync($"/api/connections/{personalBox.Id}", new { @private = false }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/tasks/{bruno.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await maya.Client.PatchAsJsonAsync($"/api/connections/{personalBox.Id}", new { @private = true }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/tasks/{bruno.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_grant_Google_ended_shows_reconnect_on_that_account_and_the_other_keeps_syncing()
    {
        factory.Clock.Set(L(3, "08:00"));
        var noa = await _host.MemberAsync("noa.grant@example.com");
        const string work = "noa.grant@example.com";
        const string personal = "noa.grant@gmail.com";
        _host.Google.Events[work] = [];
        _host.Google.Events[personal] = [];
        await _host.ConnectGoogleAsync(noa.Client, "calendar", work);
        await _host.ConnectGoogleAsync(noa.Client, "calendar", personal, another: true);
        var calendars = await ConnectionsAsync(noa.Id, "google-calendar");
        var (workCal, personalCal) = (calendars.Single(c => c.DisplayName == work), calendars.Single(c => c.DisplayName == personal));

        // A week later (an External app in Testing): the access token expired and Google refuses the refresh token.
        factory.Clock.Set(L(10, "08:00"));
        _host.Google.EndedGrants.Add(personal);
        Assert.Equal("reconnect", await SyncAsync(noa.Client, personalCal.Id));
        Assert.Null(await SyncAsync(noa.Client, workCal.Id));

        var status = await noa.Client.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        var source = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "google-calendar");
        // The source leads with the account that needs attention; each account says its own state.
        Assert.Equal("needsAttention", source.GetProperty("status").GetString());
        var accounts = source.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("displayName").GetString()!);
        Assert.Equal(("needsAttention", "reconnect"), (accounts[personal].GetProperty("status").GetString(), accounts[personal].GetProperty("error").GetString()));
        Assert.Equal("active", accounts[work].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, accounts[work].GetProperty("error").ValueKind);

        // Signing in to that account again brings it back.
        _host.Google.EndedGrants.Remove(personal);
        await _host.ConnectGoogleAsync(noa.Client, "calendar", personal, reconnect: personal);
        Assert.Null(await SyncAsync(noa.Client, personalCal.Id));
        Assert.Equal(ConnectionStatus.Active, (await ConnectionsAsync(noa.Id, "google-calendar")).Single(c => c.Id == personalCal.Id).Status);
    }
}
