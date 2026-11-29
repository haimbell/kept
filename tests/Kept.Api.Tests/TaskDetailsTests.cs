using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources.GitHub;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Slack;
using Kept.Api.Sources.Twenty;
using Kept.Api.Tests.GitHub;
using Kept.Api.Tests.Slack;
using Kept.Api.Tests.Sources;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>
/// The task panel's details: Client, Links and People from what Kept keeps, and GET /api/tasks/{id}/details reading
/// each source live with the owner's own connection (fakes only), owner only, cached, and falling back to the stored
/// line when a source fails.
/// </summary>
public sealed class TaskDetailsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeGoogle _google = new();
    private readonly FakeSlack _slack = new();
    private readonly FakeGitHub _github = new();
    private readonly FakeTwenty _twenty = new();

    private WebApplicationFactory<Program>? _app;

    private WebApplicationFactory<Program> App => _app ??= factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IGoogleClient>(_google);
        s.AddSingleton<ISlackClient>(_slack);
        s.AddSingleton<IGitHubClient>(_github);
        s.AddSingleton<ITwentyClient>(_twenty);
    }));

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = App.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>A member on Dana's team, signed in to the fake-backed app.</summary>
    private async Task<(HttpClient Client, Guid Id)> MemberAsync(string email)
    {
        var (_, id) = await factory.MemberAsync(email);
        await AsOrgAsync(async (_, db) =>
        {
            var dana = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct);
            var team = new Team { OrgId = db.CurrentOrgId!.Value, Name = $"Team {email}", ManagerId = dana };
            team.Members.Add(new TeamMember { OrgId = db.CurrentOrgId!.Value, TeamId = team.Id, UserId = id });
            db.Teams.Add(team);
        });
        return (await LoginAsync(email), id);
    }

    private async Task<T> AsOrgAsync<T>(Func<IServiceProvider, KeptDbContext, Task<T>> work)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId))
        {
            var result = await work(scope.ServiceProvider, db);
            await db.SaveChangesAsync(Ct);
            return result;
        }
    }

    private Task AsOrgAsync(Func<IServiceProvider, KeptDbContext, Task> work) => AsOrgAsync<int>(async (sp, db) => { await work(sp, db); return 0; });

    private static Connection Connect(IServiceProvider sp, KeptDbContext db, Guid? user, string provider, string credentials, Guid? by = null) => db.Connections.Add(new Connection
    {
        OrgId = db.CurrentOrgId!.Value, Provider = provider, Scope = user is null ? ConnectionScope.Org : ConnectionScope.User, UserId = user, ConnectedById = by ?? user!.Value,
        DisplayName = provider, CredentialsCiphertext = sp.GetRequiredService<ISecretProtector>().Protect(credentials),
    }).Entity;

    /// <summary>A task with one source, as intake links it: the signal (with its connection) and the source row.</summary>
    private static WorkItem TaskFrom(KeptDbContext db, Guid owner, string title, Connection? connection, string provider, string externalId, string? thread, string? url,
        string? snippet = null, string? actor = null, string? actorKey = null)
    {
        var item = new WorkItem { OrgId = db.CurrentOrgId!.Value, OwnerId = owner, CreatedById = owner, Title = title };
        db.WorkItems.Add(item);
        var signal = new IncomingSignal
        {
            OrgId = db.CurrentOrgId!.Value, UserId = owner, Provider = provider, ConnectionId = connection?.Id, Kind = SignalKind.MessageAwaitingReply, ExternalId = externalId,
            ThreadId = thread, Url = url, Title = title, Snippet = snippet, ActorName = actor, ActorKey = actorKey, OccurredAt = DateTimeOffset.UtcNow.AddHours(-1),
            Outcome = IntakeOutcome.Created, WorkItemId = item.Id,
        };
        db.IncomingSignals.Add(signal);
        db.WorkItemSources.Add(new WorkItemSource { OrgId = db.CurrentOrgId!.Value, WorkItemId = item.Id, SignalId = signal.Id, Provider = provider, ExternalId = externalId, ThreadId = thread, Url = url, Title = title });
        return item;
    }

    private static async Task<JsonElement> DetailsAsync(HttpClient client, Guid task)
    {
        var response = await client.GetAsync($"/api/tasks/{task}/details", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("sources").EnumerateArray());
    }

    [Fact]
    public async Task Gmail_shows_the_latest_client_message_live_with_its_sender_and_text()
    {
        var (maya, mayaId) = await MemberAsync("maya.details@example.com");
        const string account = "maya.details@example.com";
        _google.AddMessage(account, "thread-renewal", "Adèle Martin <adele@brightpath.example>", account, DateTimeOffset.UtcNow.AddHours(-2), "Renewal paperwork");
        var messageId = _google.Threads[account].Single(t => t.Id == "thread-renewal").Messages[0].Id;
        _google.Texts[messageId] = "Hi Maya,\nCould you send the signed order form by Friday?\n\nOn Tue, Maya wrote:\n> earlier text";
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var gmail = Connect(sp, db, mayaId, "gmail", new GoogleCredentials(account, "rt-" + account, "at-" + account, DateTimeOffset.UtcNow.AddHours(1), []).ToJson());
            await Task.CompletedTask;
            return TaskFrom(db, mayaId, "Reply to Adèle · Brightpath", gmail, "gmail", "<renewal@brightpath.example>", "thread-renewal", "https://mail.google.com/x",
                "Adèle Martin (Brightpath) · Renewal paperwork", "Adèle Martin", "adele@brightpath.example").Id;
        });

        var what = await DetailsAsync(maya, task);
        Assert.Equal(("gmail", "email", "live"), (what.GetProperty("provider").GetString(), what.GetProperty("kind").GetString(), what.GetProperty("status").GetString()));
        Assert.Equal("Renewal paperwork", what.GetProperty("title").GetString());
        Assert.Equal("Adèle Martin <adele@brightpath.example>", what.GetProperty("from").GetString());
        Assert.Equal("Hi Maya,\nCould you send the signed order form by Friday?", MailText.FromPlain(_google.Texts[messageId]));
        Assert.Contains("signed order form", what.GetProperty("text").GetString());

        // Cached for a moment: a second open doesn't read the mailbox again.
        await DetailsAsync(maya, task);
        Assert.Single(_google.TextReads);

        // People and links come with the panel itself.
        var panel = await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{task}/panel", Ct);
        Assert.True(panel.GetProperty("detailsAvailable").GetBoolean());
        Assert.Contains(panel.GetProperty("people").EnumerateArray(), p => p.GetProperty("role").GetString() == "from" && p.GetProperty("name").GetString() == "Adèle Martin");
        Assert.Contains(panel.GetProperty("links").EnumerateArray(), l => l.GetProperty("provider").GetString() == "gmail" && l.GetProperty("url").GetString() == "https://mail.google.com/x");
    }

    [Fact]
    public async Task Slack_shows_the_message_with_names_and_the_reply_count()
    {
        var (maya, mayaId) = await MemberAsync("maya.slack.details@example.com");
        _slack.Person("U1", "maya", "Maya Cohen");
        _slack.Person("U2", "dana", "Dana Levi");
        _slack.Messages["C9"] = [new SlackMessage("1732800000.000100", "U2", "<@U1> can you send the pricing deck before the call?"), new SlackMessage("1732800100.000200", "U1", "on it", ThreadTs: "1732800000.000100")];
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var slack = Connect(sp, db, mayaId, SignalProviders.Slack, new SlackCredentials("xoxp-U1-1", "U1", FakeSlack.Team, "Halden", "maya", FakeSlack.TeamUrl, SlackScopes.All).ToJson());
            await Task.CompletedTask;
            return TaskFrom(db, mayaId, "Mention in #sales", slack, SignalProviders.Slack, "slack:C9:1732800000.000100", "C9:1732800000.000100", "https://halden.slack.com/archives/C9/p1").Id;
        });

        var what = await DetailsAsync(maya, task);
        Assert.Equal(("message", "live"), (what.GetProperty("kind").GetString(), what.GetProperty("status").GetString()));
        Assert.Equal("@Maya Cohen can you send the pricing deck before the call?", what.GetProperty("text").GetString());
        Assert.Equal("Dana Levi", what.GetProperty("from").GetString());
        Assert.Equal(1, what.GetProperty("replies").GetInt32());
    }

    [Fact]
    public async Task GitHub_shows_state_labels_assignees_review_state_and_the_description()
    {
        var (maya, mayaId) = await MemberAsync("maya.github.details@example.com");
        var me = _github.Person(70_001, "maya-d", "Maya Cohen");
        var oren = _github.Person(70_002, "oren-d", "Oren Shalev");
        _github.Add(FakeGitHub.Issue("halden/pricing-api", 142, "Add the partner tier", oren, DateTimeOffset.UtcNow.AddDays(-1), pr: true,
            assignees: [oren], reviewers: [me], body: "Adds `partner` to the tiers.\n\n```cs\nsecret code\n```\n\nSee the [spec](https://x.example).") with { Labels = ["pricing", "needs-review"] });
        _github.Reviews["halden/pricing-api#142"] = [new GitHubReview(new GitHubUser(70_003, "noa-d"), "CHANGES_REQUESTED", DateTimeOffset.UtcNow.AddHours(-3))];
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var gh = Connect(sp, db, mayaId, SignalProviders.GitHub, new GitHubCredentials(70_001, "maya-d", "Maya Cohen", "gho_maya-d-1", null, null, null).ToJson());
            await Task.CompletedTask;
            return TaskFrom(db, mayaId, "Review PR #142", gh, SignalProviders.GitHub, "review:halden/pricing-api#142", "halden/pricing-api#142", "https://github.com/halden/pricing-api/pull/142").Id;
        });

        var what = await DetailsAsync(maya, task);
        Assert.Equal(("pullRequest", "live", "open"), (what.GetProperty("kind").GetString(), what.GetProperty("status").GetString(), what.GetProperty("state").GetString()));
        Assert.Equal(["pricing", "needs-review"], what.GetProperty("labels").EnumerateArray().Select(l => l.GetString()));
        Assert.Equal(["Oren Shalev (@oren-d)"], what.GetProperty("assignees").EnumerateArray().Select(l => l.GetString()));
        Assert.Equal("changesRequested", what.GetProperty("review").GetString());
        var text = what.GetProperty("text").GetString()!;
        Assert.Contains("Adds partner to the tiers.", text);
        Assert.Contains("See the spec.", text);
        Assert.DoesNotContain("secret code", text);
    }

    [Fact]
    public async Task A_CRM_linked_task_shows_the_client_with_its_record_and_live_fields()
    {
        var (maya, mayaId) = await MemberAsync("maya.crm.details@example.com");
        _twenty.Records["companies"] = ["""{"id":"co-77","name":"Lumen Labs","employees":42,"domainName":{"primaryLinkUrl":"https://lumenlabs.example"},"address":{"addressCity":"Haifa"}}"""];
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var crm = Connect(sp, db, null, "twenty", new TwentySettings("https://api.twenty.com", "key-1", null, null).ToJson(), by: mayaId);
            db.CrmRecords.Add(new CrmRecord { OrgId = db.CurrentOrgId!.Value, ConnectionId = crm.Id, Kind = CrmRecordKind.Company, ExternalId = "co-77", Name = "Lumen Labs", Domain = "lumenlabs.example", Tier = "Standard", OwnerUserId = mayaId });
            var record = db.ExternalItems.Add(new ExternalItem { OrgId = db.CurrentOrgId!.Value, ConnectionId = crm.Id, Provider = "twenty", ExternalId = "co-77", Title = "Lumen Labs", Url = "https://app.twenty.com/object/company/co-77" }).Entity;
            var item = db.WorkItems.Add(new WorkItem { OrgId = db.CurrentOrgId!.Value, OwnerId = mayaId, CreatedById = mayaId, Title = "Check in with Lumen Labs", ExternalItemId = record.Id }).Entity;
            await Task.CompletedTask;
            return item.Id;
        });

        var panel = await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{task}/panel", Ct);
        var client = panel.GetProperty("client");
        Assert.Equal(("Lumen Labs", "Standard", "crm"), (client.GetProperty("name").GetString(), client.GetProperty("tier").GetString(), client.GetProperty("tierSource").GetString()));
        Assert.Equal("https://app.twenty.com/object/company/co-77", client.GetProperty("url").GetString());
        Assert.Equal("maya.crm.details@example.com", client.GetProperty("ownerName").GetString());
        Assert.Contains(panel.GetProperty("links").EnumerateArray(), l => l.GetProperty("provider").GetString() == "twenty");

        var what = await DetailsAsync(maya, task);
        Assert.Equal(("company", "live"), (what.GetProperty("kind").GetString(), what.GetProperty("status").GetString()));
        var fields = what.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("label").GetString()!, f => f.GetProperty("value").GetString());
        Assert.Equal(("https://lumenlabs.example", "42", "Haifa"), (fields["domain"], fields["employees"], fields["city"]));
    }

    [Fact]
    public async Task Only_the_owner_reads_details_and_a_failed_source_keeps_the_stored_line()
    {
        var (maya, mayaId) = await MemberAsync("maya.private.details@example.com");
        const string account = "maya.private.details@example.com";
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var gmail = Connect(sp, db, mayaId, "gmail", new GoogleCredentials(account, "rt-" + account, "at-" + account, DateTimeOffset.UtcNow.AddHours(1), []).ToJson());
            await Task.CompletedTask;
            // The fake has no such thread: Gmail "fails".
            return TaskFrom(db, mayaId, "Reply to Pieter · Northwind", gmail, "gmail", "<seats@northwind.example>", "thread-gone", "https://mail.google.com/y",
                "Pieter de Vries (Northwind) · Adding five seats", "Pieter de Vries", "pieter@northwind.example").Id;
        });

        var what = await DetailsAsync(maya, task);
        Assert.Equal(("failed", "Pieter de Vries (Northwind) · Adding five seats", "https://mail.google.com/y"),
            (what.GetProperty("status").GetString(), what.GetProperty("text").GetString(), what.GetProperty("url").GetString()));

        // Dana manages Maya and sees the task, but the details read Maya's mailbox: not for her.
        var dana = await LoginAsync("dana@example.com");
        Assert.Equal(HttpStatusCode.OK, (await dana.GetAsync($"/api/tasks/{task}/panel", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dana.GetAsync($"/api/tasks/{task}/details", Ct)).StatusCode);
        var managerPanel = await dana.GetFromJsonAsync<JsonElement>($"/api/tasks/{task}/panel", Ct);
        Assert.False(managerPanel.GetProperty("detailsAvailable").GetBoolean());
        // The signal is Maya's own: her manager doesn't get its sender or link.
        Assert.Empty(managerPanel.GetProperty("links").EnumerateArray());
        Assert.DoesNotContain(managerPanel.GetProperty("people").EnumerateArray(), p => p.GetProperty("role").GetString() == "from");

        // Someone outside her team doesn't even see the task.
        var (other, _) = await MemberAsync("someone.else.details@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/tasks/{task}/details", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_policy_task_names_the_sender_and_client_and_who_is_waiting()
    {
        var (maya, mayaId) = await MemberAsync("maya.policy.details@example.com");
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var gmail = db.Connections.Add(new Connection { OrgId = db.CurrentOrgId!.Value, Provider = "gmail", Scope = ConnectionScope.User, UserId = mayaId, ConnectedById = mayaId, DisplayName = "gmail" }).Entity;
            db.ClientTierRules.Add(new ClientTierRule { OrgId = db.CurrentOrgId!.Value, Pattern = "orbit.example", Tier = "Key account" });
            var trigger = db.TriggerEvents.Add(new TriggerEvent { OrgId = db.CurrentOrgId!.Value, Source = TriggerSource.Mailbox, ExternalId = "<q@orbit.example>", OccurredAt = DateTimeOffset.UtcNow.AddHours(-1), Summary = "Ana Ruiz (Orbit) · Quote", Url = "https://mail.google.com/z", ClientTier = "Key account" }).Entity;
            db.TriggerThreads.Add(new TriggerThread { OrgId = db.CurrentOrgId!.Value, TriggerEventId = trigger.Id, ConnectionId = gmail.Id, UserId = mayaId, ThreadId = "t-orbit", SenderEmail = "ana@orbit.example", SenderName = "Ana Ruiz", Subject = "Quote", LastInboundAt = DateTimeOffset.UtcNow.AddHours(-1) });
            var item = db.WorkItems.Add(new WorkItem { OrgId = db.CurrentOrgId!.Value, OwnerId = mayaId, CreatedById = mayaId, Title = "Reply to Ana · Orbit", TriggerEventId = trigger.Id, TimeClass = TimeClass.DeadlineBound }).Entity;
            await Task.CompletedTask;
            return item.Id;
        });

        var panel = await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{task}/panel", Ct);
        var client = panel.GetProperty("client");
        Assert.Equal(("orbit.example", "Key account", "rule"), (client.GetProperty("domain").GetString(), client.GetProperty("tier").GetString(), client.GetProperty("tierSource").GetString()));
        Assert.Equal("Ana Ruiz <ana@orbit.example>", client.GetProperty("contact").GetString());
        Assert.NotNull(client.GetProperty("lastContactAt").GetString());
        var roles = panel.GetProperty("people").EnumerateArray().Select(p => (p.GetProperty("role").GetString(), p.GetProperty("name").GetString())).ToList();
        Assert.Contains(("from", "Ana Ruiz"), roles);
        Assert.Contains(("waiting", "Ana Ruiz"), roles);

        // No token on the connection: the stored line, not a failure.
        var what = await DetailsAsync(maya, task);
        Assert.Equal(("email", "stored", "Quote"), (what.GetProperty("kind").GetString(), what.GetProperty("status").GetString(), what.GetProperty("title").GetString()));
    }
    [Fact]
    public async Task A_Twenty_task_shows_the_task_live_not_a_company()
    {
        var (maya, mayaId) = await MemberAsync("maya.twenty.task@example.com");
        _twenty.Records["tasks"] = ["""{"id":"tk-9","title":"Send the renewal quote","status":"IN_PROGRESS","dueAt":"2026-12-04T10:00:00Z","bodyV2":{"markdown":"Use the 2027 price list."}}"""];
        var task = await AsOrgAsync(async (sp, db) =>
        {
            var crm = Connect(sp, db, null, "twenty", new TwentySettings("https://api.twenty.com", "key-t", null, null).ToJson(), by: mayaId);
            await Task.CompletedTask;
            return TaskFrom(db, mayaId, "Send the renewal quote", crm, "twenty", "task:tk-9", "twenty:task:tk-9", "https://app.twenty.com/object/task/tk-9", "Task in Twenty").Id;
        });

        var what = await DetailsAsync(maya, task);
        Assert.Equal(("task", "live", "In progress"), (what.GetProperty("kind").GetString(), what.GetProperty("status").GetString(), what.GetProperty("state").GetString()));
        Assert.Equal("Use the 2027 price list.", what.GetProperty("text").GetString());
        Assert.Equal("https://app.twenty.com/object/task/tk-9", what.GetProperty("url").GetString());
        Assert.Contains(what.GetProperty("fields").EnumerateArray(), f => f.GetProperty("label").GetString() == "due");
    }

    [Fact]
    public async Task Mail_seen_through_someone_elses_private_account_never_shows_on_another_task()
    {
        var (maya, mayaId) = await MemberAsync("maya.private.account@example.com");
        var (dan, danId) = await MemberAsync("dan.private.account@example.com");
        var (privateTask, danTask) = await AsOrgAsync(async (sp, db) =>
        {
            var personal = db.Connections.Add(new Connection { OrgId = db.CurrentOrgId!.Value, Provider = "gmail", Scope = ConnectionScope.User, UserId = mayaId, ConnectedById = mayaId, DisplayName = "maya@gmail.example", Private = true }).Entity;
            var mine = TaskFrom(db, mayaId, "Reply to Zoe · Zephyr", personal, "gmail", "<hi@zephyr.example>", "t-zephyr", "https://mail.google.com/p", "Zoe (Zephyr) · Hello", "Zoe Lane", "zoe@zephyr.example");
            mine.Private = true;
            var crm = Connect(sp, db, null, "twenty", new TwentySettings("https://api.twenty.com", "key-z", null, null).ToJson(), by: danId);
            db.CrmRecords.Add(new CrmRecord { OrgId = db.CurrentOrgId!.Value, ConnectionId = crm.Id, Kind = CrmRecordKind.Company, ExternalId = "co-zephyr", Name = "Zephyr", Domain = "zephyr.example" });
            var record = db.ExternalItems.Add(new ExternalItem { OrgId = db.CurrentOrgId!.Value, ConnectionId = crm.Id, Provider = "twenty", ExternalId = "co-zephyr", Title = "Zephyr", Url = "https://app.twenty.com/object/company/co-zephyr" }).Entity;
            var his = db.WorkItems.Add(new WorkItem { OrgId = db.CurrentOrgId!.Value, OwnerId = danId, CreatedById = danId, Title = "Check in with Zephyr", ExternalItemId = record.Id }).Entity;
            await Task.CompletedTask;
            return (mine.Id, his.Id);
        });

        // Dan's own CRM task about the same client: no "last email" from Maya's personal mailbox.
        var panel = await dan.GetFromJsonAsync<JsonElement>($"/api/tasks/{danTask}/panel", Ct);
        Assert.Equal("Zephyr", panel.GetProperty("client").GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, panel.GetProperty("client").GetProperty("lastContactAt").ValueKind);
        var managerView = await (await LoginAsync("dana@example.com")).GetFromJsonAsync<JsonElement>($"/api/tasks/{danTask}/panel", Ct);
        Assert.Equal(JsonValueKind.Null, managerView.GetProperty("client").GetProperty("lastContactAt").ValueKind);

        // Maya's private task: hers alone, details too; her manager doesn't find it.
        Assert.Equal(HttpStatusCode.OK, (await maya.GetAsync($"/api/tasks/{privateTask}/panel", Ct)).StatusCode);
        var dana = await LoginAsync("dana@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await dana.GetAsync($"/api/tasks/{privateTask}/panel", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dana.GetAsync($"/api/tasks/{privateTask}/details", Ct)).StatusCode);
    }
}
