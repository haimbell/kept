using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.Confluence;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Kept.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Confluence;

/// <summary>
/// Confluence end to end against a fake Atlassian: the per-person OAuth connection and site pick, tasks as action
/// items (due date, done in the source), mentions and comments addressed to the person (and not once they replied),
/// the cursor, 429s, rotating token refresh, privacy, disconnect and same-page dedup with other sources.
/// </summary>
public sealed class ConfluenceTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ConfluenceHost _host = ConfluenceHost.For(factory);

    private FakeConfluence Atlassian => _host.Atlassian;

    private DateTimeOffset Now => factory.Clock.GetUtcNow();

    private async Task<(HttpClient Client, Guid Id, string Account, Guid Connection)> ConnectedMemberAsync(string name)
    {
        var account = "acc-" + name;
        Atlassian.AddAccount(account, char.ToUpperInvariant(name[0]) + name[1..], $"{name}@acme.example");
        var member = await _host.MemberAsync($"{name}@acme.example");
        var connection = await _host.ConnectedAsync(member.Client, member.Id, account);
        return (member.Client, member.Id, account, connection);
    }

    [Fact]
    public async Task Connecting_needs_consent_stores_the_persons_own_encrypted_tokens_and_lets_them_pick_a_site()
    {
        factory.NextMondayMorning();
        Atlassian.AddAccount("acc-ada", "Ada", "ada@acme.example");
        var ada = await _host.MemberAsync("ada@acme.example");

        var status = await ada.Client.GetFromJsonAsync<JsonElement>("/api/connections/confluence", Ct);
        Assert.True(status.GetProperty("configured").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("connection").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.Client.PostAsJsonAsync("/api/connections/confluence/start", new { consent = false }, Ct)).StatusCode);

        // Read-only granular scopes plus offline_access, and nothing that writes.
        var start = await (await ada.Client.PostAsJsonAsync("/api/connections/confluence/start", new { consent = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var scopes = Uri.UnescapeDataString(new Uri(start.GetProperty("url").GetString()!).Query).Split(['&', '=', ' '], StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("offline_access", scopes);
        Assert.Contains("read:task:confluence", scopes);
        Assert.DoesNotContain(scopes, s => s.StartsWith("write:", StringComparison.Ordinal));

        // A permission unticked on Atlassian's screen: nothing is stored.
        Atlassian.GrantedScope = "read:me offline_access read:page:confluence";
        Assert.Equal("/settings/connections?confluence=scope", (await _host.ConnectAsync(ada.Client, "acc-ada")).Headers.Location?.OriginalString);
        Assert.False(await _host.AsOrgAsync((_, db) => db.Connections.AnyAsync(c => c.UserId == ada.Id && c.Provider == SignalProviders.Confluence, Ct)));
        Atlassian.GrantedScope = string.Join(' ', AtlassianScopes.All);

        // A forged or replayed state from another browser is refused.
        var other = await _host.LoginAsync("ada@acme.example");
        var forged = await other.GetAsync($"{ConfluenceOAuthModule.CallbackPath}?code=code:acc-ada&state=nonsense", Ct);
        Assert.Equal("/settings/connections?confluence=invalid", forged.Headers.Location?.OriginalString);

        // Two Confluence sites (and a Jira-only one, which is skipped): the person picks one before anything is read.
        Atlassian.Sites.Add(new AtlassianSite("cloud-beta", "https://beta.atlassian.net", "Beta", ["read:page:confluence", "search:confluence"]));
        Atlassian.Sites.Add(new AtlassianSite("cloud-jira", "https://jira-only.atlassian.net", "Jira", ["read:jira-work"]));
        Assert.Equal("/settings/connections?confluence=pickSite", (await _host.ConnectAsync(ada.Client, "acc-ada")).Headers.Location?.OriginalString);
        status = await ada.Client.GetFromJsonAsync<JsonElement>("/api/connections/confluence", Ct);
        var connection = status.GetProperty("connection");
        Assert.Equal("needsAttention", connection.GetProperty("status").GetString());
        Assert.Equal(["cloud-acme", "cloud-beta"], connection.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("id").GetString()).Order());
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.Client.PutAsJsonAsync("/api/connections/confluence/site", new { siteId = "cloud-jira" }, Ct)).StatusCode);

        var picked = await (await ada.Client.PutAsJsonAsync("/api/connections/confluence/site", new { siteId = FakeConfluence.CloudId }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("active", picked.GetProperty("status").GetString());
        Assert.Equal("acme.atlassian.net · ada@acme.example", picked.GetProperty("displayName").GetString());

        // Naming the site at start skips the pick.
        Assert.Equal("/settings/connections?connected=confluence", (await _host.ConnectAsync(ada.Client, "acc-ada", site: "beta.atlassian.net")).Headers.Location?.OriginalString);

        var id = picked.GetProperty("id").GetGuid();
        var stored = await _host.ConnectionAsync(id);
        Assert.Equal((ada.Id, ada.Id, ConnectionScope.User), (stored.UserId, stored.ConnectedById, stored.Scope));
        Assert.DoesNotContain("rt-acc-ada", stored.CredentialsCiphertext);
        Assert.Equal("cloud-beta", (await _host.CredentialsAsync(id)).SiteId);
        // The sync job is due now.
        Assert.True(await _host.AsOrgAsync((_, db) => db.JobLeases.AnyAsync(j => j.ConnectionId == id && j.NextRunAt <= Now, Ct)));
    }

    [Fact]
    public async Task An_open_task_becomes_an_action_item_with_its_due_date_and_ticking_it_done_resolves_it_in_the_source()
    {
        factory.NextMondayMorning();
        var maya = await ConnectedMemberAsync("maya");
        Atlassian.AddAccount("acc-dana", "Dana");
        var page = Atlassian.AddPage("1001", "Q3 pricing review", ownerId: "acc-dana", space: "SALES");
        var due = Now.AddDays(2).Date.AddHours(15);
        Atlassian.AddTask("t-1", page, assignee: maya.Account, creator: "acc-dana", "Send the updated tiers to legal", Now.AddHours(-3), new DateTimeOffset(due, TimeSpan.Zero));
        Atlassian.AddTask("t-other", page, assignee: "acc-dana", creator: "acc-dana", "Not Maya's", Now.AddHours(-3));

        Assert.Equal(JsonValueKind.Null, (await _host.SyncAsync(maya.Client, maya.Connection)).ValueKind);

        var signal = Assert.Single(await _host.SignalsAsync(maya.Id));
        Assert.Equal((SignalKind.ActionItem, "task:t-1", "page:1001"), (signal.Kind, signal.ExternalId, signal.ThreadId));
        Assert.Equal(FakeConfluence.PageUrl(page), signal.Url);
        Assert.Equal("Q3 pricing review", signal.Title);
        Assert.Equal("Send the updated tiers to legal", signal.ActionTitle);
        Assert.Equal(("Dana", "SALES space"), (signal.ActorName, signal.Channel));
        Assert.Equal(new DateTimeOffset(due, TimeSpan.Zero), signal.DueAt);
        Assert.Equal(IntakeOutcome.Created, signal.Outcome);
        // The due date is carried into the task's deadline.
        var work = await _host.AsOrgAsync((_, db) => db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == signal.WorkItemId, Ct));
        Assert.Equal((maya.Id, new DateTimeOffset(due, TimeSpan.Zero)), (work.OwnerId, work.DeadlineAt));

        var item = (await maya.Client.GetFromJsonAsync<JsonElement>("/api/incoming", Ct)).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(("actionItem", "confluence"), (item.GetProperty("kind").GetString(), item.GetProperty("provider").GetString()));

        // Ticked done in Confluence: resolved in the source, and Kept suggests done (the person confirms).
        factory.Clock.Set(Now.AddMinutes(10));
        Atlassian.CompleteTask("t-1", maya.Account, Now.AddMinutes(-2));
        await _host.SyncAsync(maya.Client, maya.Connection);
        signal = Assert.Single(await _host.SignalsAsync(maya.Id));
        Assert.True(signal.ResolvedInSource);
        Assert.True(signal.SuggestDone);
        Assert.Equal(maya.Id, signal.ResolvedByUserId);
        Assert.Equal(WorkStatus.Open, (await _host.AsOrgAsync((_, db) => db.WorkItems.AsNoTracking().SingleAsync(w => w.Id == signal.WorkItemId, Ct))).Status);
    }

    [Fact]
    public async Task Mentions_replies_and_comments_on_own_pages_become_mentions_until_the_person_replies()
    {
        factory.NextMondayMorning();
        var noa = await ConnectedMemberAsync("noa");
        Atlassian.AddAccount("acc-dan", "Dan");
        var dansPage = Atlassian.AddPage("2001", "Launch checklist", ownerId: "acc-dan");
        var noasPage = Atlassian.AddPage("2002", "Partner playbook", ownerId: noa.Account, space: "PART");
        var t0 = Now.AddHours(-5);

        Atlassian.AddComment("c-mention", dansPage, "acc-dan", $"{FakeConfluence.Mention(noa.Account)} can you check the pricing row?", t0);
        Atlassian.AddComment("c-mine", dansPage, noa.Account, "I think step 2 is out of date.", t0.AddMinutes(5));
        Atlassian.AddComment("c-reply", dansPage, "acc-dan", "Good catch, which part?", t0.AddMinutes(10), "c-mine");
        Atlassian.AddComment("c-onmine", noasPage, "acc-dan", "Step 3 still mentions the old portal.", t0.AddMinutes(15));
        Atlassian.AddComment("c-noise", dansPage, "acc-dan", "Note to self: rename this page.", t0.AddMinutes(20));
        // Already answered before Kept ever saw it: not news.
        Atlassian.AddComment("c-answered", dansPage, "acc-dan", $"{FakeConfluence.Mention(noa.Account)} is this final?", t0.AddMinutes(25));
        Atlassian.AddComment("c-answer", dansPage, noa.Account, "Yes, final.", t0.AddMinutes(30), "c-answered");
        Atlassian.EditPage(dansPage, "acc-dan", $"<p>Owner of the pricing row: {FakeConfluence.Mention(noa.Account)} please confirm by Friday.</p>", t0.AddMinutes(35));

        await _host.SyncAsync(noa.Client, noa.Connection);

        var signals = (await _host.SignalsAsync(noa.Id)).ToDictionary(s => s.ExternalId);
        Assert.Equal(["comment:c-mention", "comment:c-onmine", "comment:c-reply", "page-mention:2001"], signals.Keys.Order());
        Assert.All(signals.Values, s => Assert.Equal(SignalKind.Mention, s.Kind));
        Assert.All(signals.Values, s => Assert.False(s.ResolvedInSource));

        var mention = signals["comment:c-mention"];
        Assert.Equal((FakeConfluence.PageUrl(dansPage), "Launch checklist", "comment-thread:c-mention"), (mention.Url, mention.Title, mention.ThreadId));
        Assert.Contains($"{FakeConfluence.PageUrl(dansPage)}?focusedCommentId=c-mention#comment-c-mention", mention.RelatedUrls);
        Assert.Equal("Dan mentioned you: @Noa can you check the pricing row?", mention.Snippet);
        Assert.Equal(("Dan", "Reply to Dan · Launch checklist"), (mention.ActorName, mention.ActionTitle));
        Assert.Equal("comment-thread:c-mine", signals["comment:c-reply"].ThreadId);
        Assert.Equal("PART space", signals["comment:c-onmine"].Channel);
        Assert.Contains("@Noa please confirm by Friday", signals["page-mention:2001"].Snippet);

        // Noa replies in the first thread (in a later window): that mention is resolved in the source.
        factory.Clock.Set(Now.AddMinutes(10));
        Atlassian.AddComment("c-noa-reply", dansPage, noa.Account, "Checked, it's right.", Now.AddMinutes(-1), "c-mention");
        await _host.SyncAsync(noa.Client, noa.Connection);
        signals = (await _host.SignalsAsync(noa.Id)).ToDictionary(s => s.ExternalId);
        Assert.True(signals["comment:c-mention"].ResolvedInSource);
        Assert.Equal(noa.Id, signals["comment:c-mention"].ResolvedByUserId);
        Assert.False(signals["comment:c-reply"].ResolvedInSource);

        // Dan edits his answered comment later: it does not reopen.
        factory.Clock.Set(Now.AddMinutes(10));
        lock (Atlassian.Content)
        {
            var i = Atlassian.Content.FindIndex(c => c.Id == "c-mention");
            Atlassian.Content[i] = Atlassian.Content[i] with { ModifiedAt = Now.AddMinutes(-1), Body = Atlassian.Content[i].Body + " (edited)" };
        }

        await _host.SyncAsync(noa.Client, noa.Connection);
        Assert.True((await _host.SignalsAsync(noa.Id)).Single(s => s.ExternalId == "comment:c-mention").ResolvedInSource);

        // Noa comments on the page that mentioned her: the page mention is answered too.
        factory.Clock.Set(Now.AddMinutes(10));
        Atlassian.AddComment("c-noa-page", dansPage, noa.Account, "Confirmed.", Now.AddMinutes(-1));
        await _host.SyncAsync(noa.Client, noa.Connection);
        Assert.True((await _host.SignalsAsync(noa.Id)).Single(s => s.ExternalId == "page-mention:2001").ResolvedInSource);
    }

    [Fact]
    public async Task The_cursor_moves_the_lastmodified_window_forward_with_a_small_overlap()
    {
        factory.NextMondayMorning();
        var sam = await ConnectedMemberAsync("sam");
        var first = Now;
        await _host.SyncAsync(sam.Client, sam.Connection);
        var lookback = Atlassian.Queries.ToList();
        Assert.Equal(2, lookback.Count);
        Assert.All(lookback, q => Assert.Equal(first.AddDays(-14), q.From));
        Assert.Contains(lookback, q => q.MentionsMe && q.Types.SequenceEqual(["page", "blogpost"]));
        Assert.Contains(lookback, q => !q.MentionsMe && q.Types.SequenceEqual(["comment"]));
        // CQL dates are read in the person's Confluence time zone, fetched once.
        Assert.All(lookback, q => Assert.Equal("Europe/Malta", q.TimeZone));

        var stored = await _host.ConnectionAsync(sam.Connection);
        Assert.Equal(first, DateTimeOffset.Parse(stored.SyncCursor!, CultureInfo.InvariantCulture));

        factory.Clock.Set(first.AddMinutes(7));
        Atlassian.Queries.Clear();
        await _host.SyncAsync(sam.Client, sam.Connection);
        Assert.All(Atlassian.Queries, q => Assert.Equal(first - ConfluenceConnector.Overlap, q.From));
        Assert.Equal(first.AddMinutes(7), DateTimeOffset.Parse((await _host.ConnectionAsync(sam.Connection)).SyncCursor!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_rate_limit_keeps_what_was_read_and_resumes_from_the_same_cursor()
    {
        factory.NextMondayMorning();
        var tom = await ConnectedMemberAsync("tom");
        Atlassian.AddAccount("acc-lea", "Lea");
        var page = Atlassian.AddPage("3001", "Seat forecast", ownerId: "acc-lea");
        Atlassian.AddTask("t-tom", page, tom.Account, "acc-lea", "Update the Northwind line", Now.AddHours(-1));
        Atlassian.AddComment("c-tom", page, "acc-lea", $"{FakeConfluence.Mention(tom.Account)} numbers?", Now.AddHours(-1));
        var cursorBefore = (await _host.ConnectionAsync(tom.Connection)).SyncCursor;

        Atlassian.RateLimitedSearches = 1;
        Assert.Equal(JsonValueKind.Null, (await _host.SyncAsync(tom.Client, tom.Connection)).ValueKind);
        // The tasks were read before the 429; the comments wait for the next run, from the same cursor.
        Assert.Equal(["task:t-tom"], (await _host.SignalsAsync(tom.Id)).Select(s => s.ExternalId));
        Assert.Equal(cursorBefore, (await _host.ConnectionAsync(tom.Connection)).SyncCursor);

        factory.Clock.Set(Now.AddMinutes(5));
        await _host.SyncAsync(tom.Client, tom.Connection);
        Assert.Equal(["comment:c-tom", "task:t-tom"], (await _host.SignalsAsync(tom.Id)).Select(s => s.ExternalId).Order());
        Assert.NotNull((await _host.ConnectionAsync(tom.Connection)).SyncCursor);
    }

    [Fact]
    public async Task An_expired_access_token_is_refreshed_and_the_rotated_refresh_token_is_saved_at_once()
    {
        factory.NextMondayMorning();
        var lea = await ConnectedMemberAsync("lea");
        Assert.Equal("rt-acc-lea-0", (await _host.CredentialsAsync(lea.Connection)).RefreshToken);

        // Within the hour: no refresh.
        await _host.SyncAsync(lea.Client, lea.Connection);
        Assert.Empty(Atlassian.RefreshesUsed);

        // Two hours later the sync refreshes first; it then fails, but the new pair is already stored.
        factory.Clock.Set(Now.AddHours(2));
        Atlassian.FailSearchWith = new InvalidOperationException("boom");
        Assert.Equal("InvalidOperationException", (await _host.SyncAsync(lea.Client, lea.Connection)).GetString());
        var creds = await _host.CredentialsAsync(lea.Connection);
        Assert.Equal(["rt-acc-lea-0"], Atlassian.RefreshesUsed);
        Assert.StartsWith("rt-acc-lea-", creds.RefreshToken);
        Assert.NotEqual("rt-acc-lea-0", creds.RefreshToken);

        // The next sync uses the fresh access token; no second refresh, no reuse of the spent refresh token.
        Atlassian.FailSearchWith = null;
        Atlassian.TokensUsed.Clear();
        Assert.Equal(JsonValueKind.Null, (await _host.SyncAsync(lea.Client, lea.Connection)).ValueKind);
        Assert.Single(Atlassian.RefreshesUsed);
        Assert.All(Atlassian.TokensUsed, t => Assert.Equal(creds.AccessToken, t));

        // An access token refused early is refreshed once and the sync carries on.
        Atlassian.RefusedAccessTokens.Add(creds.AccessToken!);
        Assert.Equal(JsonValueKind.Null, (await _host.SyncAsync(lea.Client, lea.Connection)).ValueKind);
        Assert.Equal(2, Atlassian.RefreshesUsed.Count);

        // The grant revoked on Atlassian's side: the person must reconnect.
        Atlassian.SpentRefreshTokens.Add((await _host.CredentialsAsync(lea.Connection)).RefreshToken);
        factory.Clock.Set(Now.AddHours(2));
        Assert.Equal("auth", (await _host.SyncAsync(lea.Client, lea.Connection)).GetString());
        Assert.Equal(ConnectionStatus.NeedsAttention, (await _host.ConnectionAsync(lea.Connection)).Status);
    }

    [Fact]
    public async Task Only_the_persons_own_token_is_used_only_a_snippet_is_kept_and_a_manager_sees_connected_only()
    {
        factory.NextMondayMorning();
        await factory.ManagerAsync();
        var dana = await _host.LoginAsync("dana@example.com");
        var ori = await ConnectedMemberAsync("ori");
        var eli = await ConnectedMemberAsync("eli");
        var unconnected = await _host.MemberAsync("gil@acme.example");
        await _host.AsOrgAsync(async (_, db) =>
        {
            var team = new Kept.Core.Organisations.Team { Name = "Confluence team", ManagerId = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct) };
            db.Teams.Add(team);
            db.TeamMembers.AddRange(
                new Kept.Core.Organisations.TeamMember { TeamId = team.Id, UserId = ori.Id },
                new Kept.Core.Organisations.TeamMember { TeamId = team.Id, UserId = unconnected.Id });
        });

        var page = Atlassian.AddPage("4001", "Salary bands 2027", ownerId: eli.Account, space: "HR");
        var secretTail = "THE-FULL-PAGE-TEXT-NEVER-STORED";
        Atlassian.AddComment("c-long", page, eli.Account, $"{FakeConfluence.Mention(ori.Account)} {string.Concat(Enumerable.Repeat("context words ", 120))}{secretTail}", Now.AddHours(-1));

        Atlassian.TokensUsed.Clear();
        await _host.SyncAsync(ori.Client, ori.Connection);
        Assert.All(Atlassian.TokensUsed, t => Assert.StartsWith("at-acc-ori-", t));

        var signal = Assert.Single(await _host.SignalsAsync(ori.Id));
        Assert.True(signal.Snippet!.Length <= IncomingSignal.MaxSnippet);
        Assert.DoesNotContain(secretTail, signal.Snippet);
        Assert.DoesNotContain(secretTail, JsonSerializer.Serialize(signal));

        // Nobody else sees Ori's Confluence items; the manager sees connected yes or no, nothing more.
        foreach (var other in new[] { eli.Client, dana })
        {
            Assert.DoesNotContain("Salary bands", await other.GetStringAsync("/api/incoming", Ct));
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/incoming/{signal.Id}", Ct)).StatusCode);
        }

        var status = await dana.GetStringAsync("/api/sources/status", Ct);
        Assert.DoesNotContain("Salary", status);
        Assert.DoesNotContain("acme.atlassian.net", status);
        var team = JsonDocument.Parse(status).RootElement.GetProperty("team").EnumerateArray().ToList();
        Assert.True(team.Single(p => p.GetProperty("userId").GetGuid() == ori.Id).GetProperty("connected").GetProperty("confluence").GetBoolean());
        Assert.False(team.Single(p => p.GetProperty("userId").GetGuid() == unconnected.Id).GetProperty("connected").GetProperty("confluence").GetBoolean());

        // Nobody syncs, reads or removes someone else's connection.
        Assert.Equal(HttpStatusCode.Forbidden, (await eli.Client.PostAsync($"/api/connections/{ori.Connection}/sync", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dana.DeleteAsync($"/api/connections/{ori.Connection}", Ct)).StatusCode);
        var eliView = await eli.Client.GetFromJsonAsync<JsonElement>("/api/connections/confluence", Ct);
        Assert.Equal(eli.Connection, eliView.GetProperty("connection").GetProperty("id").GetGuid());

        // Ori's own source row shows the connection and today's count.
        var mine = (await ori.Client.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct)).GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == "confluence");
        Assert.True(mine.GetProperty("connected").GetBoolean());
        Assert.True(mine.GetProperty("needsConsent").GetBoolean());
        Assert.Equal(1, mine.GetProperty("today").GetProperty("received").GetInt32());
    }

    [Fact]
    public async Task Disconnecting_deletes_the_tokens_and_the_signals_and_stops_syncing()
    {
        factory.NextMondayMorning();
        var ivy = await ConnectedMemberAsync("ivy");
        Atlassian.AddAccount("acc-ben", "Ben");
        var page = Atlassian.AddPage("5001", "Roadmap", ownerId: "acc-ben");
        Atlassian.AddTask("t-ivy", page, ivy.Account, "acc-ben", "Write the Q4 summary", Now.AddHours(-1));
        await _host.SyncAsync(ivy.Client, ivy.Connection);
        Assert.Single(await _host.SignalsAsync(ivy.Id));

        Assert.Equal(HttpStatusCode.NoContent, (await ivy.Client.DeleteAsync($"/api/connections/{ivy.Connection}", Ct)).StatusCode);
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.False(await db.Connections.AnyAsync(c => c.Id == ivy.Connection, Ct));
            Assert.False(await db.JobLeases.AnyAsync(j => j.ConnectionId == ivy.Connection, Ct));
        });
        Assert.Empty(await _host.SignalsAsync(ivy.Id));

        Atlassian.TokensUsed.Clear();
        Assert.Equal(HttpStatusCode.NotFound, (await ivy.Client.PostAsync($"/api/connections/{ivy.Connection}/sync", null, Ct)).StatusCode);
        await _host.App.Services.GetRequiredService<Kept.Api.Sources.Sync.SyncService>().RunDueAsync(Ct);
        Assert.DoesNotContain(Atlassian.TokensUsed, t => t.StartsWith("at-acc-ivy-", StringComparison.Ordinal));
        Assert.Equal(JsonValueKind.Null, (await ivy.Client.GetFromJsonAsync<JsonElement>("/api/connections/confluence", Ct)).GetProperty("connection").ValueKind);
    }

    [Fact]
    public async Task A_slack_thread_linking_the_same_page_merges_with_the_confluence_task_and_vice_versa()
    {
        factory.NextMondayMorning();
        var uri = await ConnectedMemberAsync("uri");
        Atlassian.AddAccount("acc-kim", "Kim");
        var page = Atlassian.AddPage("6001", "Brightpath renewal plan", ownerId: "acc-kim", space: "SALES");
        Atlassian.AddTask("t-uri", page, uri.Account, "acc-kim", "Confirm the seat count", Now.AddHours(-1));
        await _host.SyncAsync(uri.Client, uri.Connection);
        var task = Assert.Single(await _host.SignalsAsync(uri.Id));

        // A Slack message that links the page: the same work, no second task.
        var slack = await _host.AsOrgAsync((sp, _) => sp.GetRequiredService<ISignalSink>().UpsertAsync(new Signal
        {
            UserId = uri.Id,
            Provider = SignalProviders.Slack,
            Kind = SignalKind.Mention,
            ExternalId = "slack-1",
            ThreadId = "slack-1",
            Url = "https://acme.slack.com/archives/C1/p1",
            Title = "Kim: can you confirm the seats on the renewal plan?",
            RelatedUrls = [FakeConfluence.PageUrl(page) + "/"],
            Actor = new SignalActor("Kim", Handle: "@kim"),
            OccurredAt = Now.AddMinutes(-5),
        }, Ct));
        Assert.Equal((IntakeOutcome.Linked, task.WorkItemId), (slack.Outcome, slack.WorkItemId));

        // The other way round: open work whose source is the page picks up a Confluence mention on it.
        var manual = await _host.AsOrgAsync(async (_, db) =>
        {
            var work = new WorkItem { OwnerId = uri.Id, CreatedById = uri.Id, Title = "Tidy the launch page", SourceUrl = "https://acme.atlassian.net/wiki/spaces/ENG/pages/6002/Launch", HintEffortSeconds = 1800 };
            db.WorkItems.Add(work);
            await Task.CompletedTask;
            return work.Id;
        });
        var launch = Atlassian.AddPage("6002", "Launch", ownerId: "acc-kim");
        Atlassian.AddComment("c-launch", launch, "acc-kim", $"{FakeConfluence.Mention(uri.Account)} still on for Thursday?", Now.AddMinutes(-3));
        factory.Clock.Set(Now.AddMinutes(10));
        await _host.SyncAsync(uri.Client, uri.Connection);
        var mention = (await _host.SignalsAsync(uri.Id)).Single(s => s.ExternalId == "comment:c-launch");
        Assert.Equal((IntakeOutcome.Linked, manual), (mention.Outcome, mention.WorkItemId));
    }
}
