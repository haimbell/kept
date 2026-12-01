using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Core.Alerts;
using Kept.Core.Intake;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests.Intake;

/// <summary>
/// Intake without an AI provider: connector signals through the leased runner, the rules-only fallback, same-thread
/// dedup, noise, feedback rules, done in the source, the signup webhook through the sink, privacy and the MCP tools.
/// </summary>
public sealed class IntakeTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IntakeHost _host = IntakeHost.For(factory);

    private Signal Mention(Guid userId, string id, string channel = "#sales", string? thread = null, SignalActor? actor = null, string title = "Can you send the pricing deck?") => new()
    {
        UserId = userId,
        Provider = FakeChatConnector.Name,
        Kind = SignalKind.Mention,
        ExternalId = id,
        ThreadId = thread ?? id,
        Url = $"https://chat.example/{id}",
        Title = title,
        Snippet = "@maya can you send the pricing deck before the call?",
        Actor = actor ?? new SignalActor("Dana", "dana@example.com", "@dana"),
        Channel = channel,
        OccurredAt = factory.Clock.GetUtcNow().AddMinutes(-5),
    };

    private async Task SyncAsync(HttpClient client, Guid connectionId)
    {
        var response = await client.PostAsync($"/api/connections/{connectionId}/sync", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await IntakeHost.Json(response)).GetProperty("error").ValueKind);
    }

    private async Task<JsonElement> IncomingAsync(HttpClient client, string query = "") =>
        await client.GetFromJsonAsync<JsonElement>("/api/incoming" + query, Ct);

    [Fact]
    public async Task A_connector_signal_becomes_planned_work_with_the_rules_defaults_when_no_ai_is_set_up()
    {
        factory.NextMondayMorning();
        var maya = await _host.MemberAsync("maya.intake@example.com");
        var connection = await _host.ConnectChatAsync(maya.Id);
        _host.Chat.Pending.Enqueue(Mention(maya.Id, "m-1") with { UserId = null });

        await SyncAsync(maya.Client, connection);

        // The runner pulled for Maya's own connection; her connection speaks only for her, and the cursor is kept.
        var pull = Assert.Single(_host.Chat.Pulls);
        Assert.Equal((maya.Id, connection), (pull.UserId, pull.ConnectionId));
        await _host.AsOrgAsync(async (_, db) => Assert.Equal("cursor-1", (await db.Connections.SingleAsync(c => c.Id == connection, Ct)).SyncCursor));

        var (signal, task) = await _host.AsOrgAsync(async (_, db) =>
        {
            var s = await db.IncomingSignals.SingleAsync(x => x.ExternalId == "m-1", Ct);
            return (s, await db.WorkItems.SingleAsync(w => w.Id == s.WorkItemId, Ct));
        });
        Assert.Equal((maya.Id, IntakeOutcome.Created, IntakeDecider.Fallback), (signal.UserId, signal.Outcome, signal.DecidedBy));
        Assert.Equal("Mention from Dana in #sales; needs your reply; about 10 min", signal.Reason);
        Assert.Equal((maya.Id, "Can you send the pricing deck?", 600, 10), (task.OwnerId, task.Title, task.HintEffortSeconds, task.MinBlockMinutes));
        await _host.AsOrgAsync(async (_, db) =>
        {
            // The interrupt replan placed it in Maya's day, and no AI was called (none is set up).
            Assert.True(await db.ScheduledBlocks.AnyAsync(b => b.WorkItemId == task.Id, Ct));
            Assert.Equal(0, await db.AiUsage.CountAsync(Ct));
            Assert.Contains("Intake:", (await db.PlanEvents.SingleAsync(e => e.WorkItemId == task.Id && e.Kind == PlanEventKind.Created, Ct)).Reason);
        });

        var item = Assert.Single((await IncomingAsync(maya.Client)).GetProperty("items").EnumerateArray());
        Assert.Equal(("created", "fallback", task.Id), (item.GetProperty("outcome").GetString(), item.GetProperty("decidedBy").GetString(), item.GetProperty("work").GetProperty("id").GetGuid()));
        var chip = Assert.Single(item.GetProperty("sources").EnumerateArray());
        Assert.Equal((FakeChatConnector.Name, "https://chat.example/m-1"), (chip.GetProperty("provider").GetString(), chip.GetProperty("url").GetString()));
        Assert.True(item.GetProperty("external").GetBoolean());

        // The same signal again is the same row; a second message in the thread is the same task.
        _host.Chat.Pending.Enqueue(Mention(maya.Id, "m-1"));
        _host.Chat.Pending.Enqueue(Mention(maya.Id, "m-2", thread: "m-1", title: "Also the logo?"));
        await SyncAsync(maya.Client, connection);
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.Equal(2, await db.IncomingSignals.CountAsync(x => x.UserId == maya.Id, Ct));
            Assert.Equal(1, await db.WorkItems.CountAsync(w => w.OwnerId == maya.Id, Ct));
            var second = await db.IncomingSignals.SingleAsync(x => x.ExternalId == "m-2", Ct);
            Assert.Equal((IntakeOutcome.Linked, "same-thread", (Guid?)task.Id), (second.Outcome, second.Rule, second.WorkItemId));
        });

        var tasks = await maya.Client.GetFromJsonAsync<JsonElement>($"/api/tasks/{task.Id}/sources", Ct);
        Assert.Equal(2, tasks.GetArrayLength());

        var status = await maya.Client.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct);
        var chat = status.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("provider").GetString() == FakeChatConnector.Name);
        Assert.True(chat.GetProperty("connected").GetBoolean());
        Assert.Equal((2, 1, 1, 1), (chat.GetProperty("today").GetProperty("received").GetInt32(), chat.GetProperty("today").GetProperty("created").GetInt32(),
            chat.GetProperty("today").GetProperty("linked").GetInt32(), chat.GetProperty("openTasks").GetInt32()));
        Assert.NotEqual(JsonValueKind.Null, chat.GetProperty("lastSyncAt").ValueKind);
    }

    [Fact]
    public async Task Noise_and_team_wide_signals_without_a_policy_are_ignored_with_a_reason()
    {
        factory.NextMondayMorning();
        var noa = await _host.MemberAsync("noa.noise@example.com");
        var bot = await _host.EmitAsync(Mention(noa.Id, "n-bot", actor: new SignalActor("Deploy bot", Bot: true)));
        var own = await _host.EmitAsync(Mention(noa.Id, "n-own", actor: new SignalActor("Noa", "noa.noise@example.com")));
        var team = await _host.EmitAsync(Mention(noa.Id, "n-team") with { UserId = null });
        Assert.All(new[] { bot, own, team }, r => Assert.Equal((IntakeOutcome.Ignored, (Guid?)null), (r.Outcome, r.WorkItemId)));

        var reasons = (await IncomingAsync(noa.Client, "?outcome=ignored")).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("reason").GetString()).ToList();
        Assert.Contains("From a bot (Deploy bot): nobody is waiting on you", reasons);
        Assert.Contains("Your own message", reasons);
        // The team-wide one has no owner, so nobody but an admin sees it.
        Assert.Equal(2, reasons.Count);
    }

    [Fact]
    public async Task Not_relevant_drops_the_task_and_becomes_a_rule_and_wrong_brings_it_back()
    {
        factory.NextMondayMorning();
        var sam = await _host.MemberAsync("sam.feedback@example.com");
        var first = await _host.EmitAsync(Mention(sam.Id, "f-1", channel: "#random"));
        Assert.Equal(IntakeOutcome.Created, first.Outcome);

        var notRelevant = await IntakeHost.Json(await sam.Client.PostAsJsonAsync($"/api/incoming/{first.SignalId}/feedback", new { kind = "notRelevant" }, Ct));
        Assert.Equal("dropped", notRelevant.GetProperty("effect").GetString());
        Assert.Equal("Ignore Fake-chat mentions in #random", notRelevant.GetProperty("rule").GetProperty("description").GetString());
        Assert.Equal(WorkStatus.Dropped, (await _host.AsOrgAsync(async (_, db) => await db.WorkItems.SingleAsync(w => w.Id == first.WorkItemId, Ct))).Status);

        // The next mention in #random is ignored by Sam's rule; #sales still plans.
        var second = await _host.EmitAsync(Mention(sam.Id, "f-2", channel: "#random"));
        Assert.Equal(IntakeOutcome.Ignored, second.Outcome);
        var ignored = await sam.Client.GetFromJsonAsync<JsonElement>($"/api/incoming/{second.SignalId}", Ct);
        Assert.Equal(("personRule", "Your rule: Ignore Fake-chat mentions in #random"), (ignored.GetProperty("decidedBy").GetString(), ignored.GetProperty("reason").GetString()));
        Assert.Equal(IntakeOutcome.Created, (await _host.EmitAsync(Mention(sam.Id, "f-3", channel: "#sales"))).Outcome);
        Assert.Single((await sam.Client.GetFromJsonAsync<JsonElement>("/api/intake/rules", Ct)).EnumerateArray());

        // "Wrong": it was work after all. The rule goes and the task is planned.
        var wrong = await IntakeHost.Json(await sam.Client.PostAsJsonAsync($"/api/incoming/{second.SignalId}/feedback", new { kind = "wrong", note = "Dana needs it" }, Ct));
        Assert.Equal("created", wrong.GetProperty("effect").GetString());
        Assert.Equal("created", wrong.GetProperty("item").GetProperty("outcome").GetString());
        Assert.Empty((await sam.Client.GetFromJsonAsync<JsonElement>("/api/intake/rules", Ct)).EnumerateArray());

        // "Not now": the task waits for room, and similar ones are planned that way.
        var later = await IntakeHost.Json(await sam.Client.PostAsJsonAsync($"/api/incoming/{wrong.GetProperty("item").GetProperty("id").GetGuid()}/feedback", new { kind = "notNow" }, Ct));
        Assert.Equal("deferred", later.GetProperty("effect").GetString());
        var next = await _host.EmitAsync(Mention(sam.Id, "f-4", channel: "#random"));
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.Equal(Horizon.WhenThereIsRoom, (await db.WorkItems.SingleAsync(w => w.Id == wrong.GetProperty("item").GetProperty("work").GetProperty("id").GetGuid(), Ct)).Horizon);
            Assert.Equal(Horizon.WhenThereIsRoom, (await db.WorkItems.SingleAsync(w => w.Id == next.WorkItemId, Ct)).Horizon);
            Assert.Equal(IntakeFeedback.NotNow, (await db.IncomingSignals.SingleAsync(s => s.Id == second.SignalId, Ct)).Feedback);
        });

        Assert.Equal(HttpStatusCode.BadRequest, (await sam.Client.PostAsJsonAsync($"/api/incoming/{first.SignalId}/feedback", new { kind = "none" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Not_relevant_on_the_task_drops_it_alone_or_with_a_rule_and_only_for_its_owner()
    {
        factory.NextMondayMorning();
        var rina = await _host.MemberAsync("rina.irrelevant@example.com");
        var other = await _host.MemberAsync("other.irrelevant@example.com");
        var one = await _host.EmitAsync(Mention(rina.Id, "nr-1", channel: "#news"));
        var two = await _host.EmitAsync(Mention(rina.Id, "nr-2", channel: "#news"));
        var panel = await rina.Client.GetFromJsonAsync<JsonElement>($"/api/tasks/{one.WorkItemId}/panel", Ct);
        Assert.True(panel.GetProperty("canDismiss").GetBoolean());

        // Someone else can't, and a task Rina made by hand has nothing to act on.
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsJsonAsync($"/api/tasks/{one.WorkItemId}/not-relevant", new { }, Ct)).StatusCode);
        var manual = await IntakeHost.Json(await rina.Client.PostAsJsonAsync("/api/tasks", new { title = "By hand" }, Ct));
        Assert.Equal(HttpStatusCode.Conflict, (await rina.Client.PostAsJsonAsync($"/api/tasks/{manual.GetProperty("id").GetGuid()}/not-relevant", new { }, Ct)).StatusCode);

        // Just this one: dropped, no rule, and the next one in #news still plans.
        var alone = await IntakeHost.Json(await rina.Client.PostAsJsonAsync($"/api/tasks/{one.WorkItemId}/not-relevant", new { }, Ct));
        Assert.Equal(("dropped", JsonValueKind.Null), (alone.GetProperty("effect").GetString(), alone.GetProperty("rule").ValueKind));
        Assert.Empty((await rina.Client.GetFromJsonAsync<JsonElement>("/api/intake/rules", Ct)).EnumerateArray());
        Assert.False((await rina.Client.GetFromJsonAsync<JsonElement>($"/api/tasks/{one.WorkItemId}/panel", Ct)).GetProperty("canDismiss").GetBoolean());

        // And things like this: dropped, and the next mention in #news is ignored.
        var similar = await IntakeHost.Json(await rina.Client.PostAsJsonAsync($"/api/tasks/{two.WorkItemId}/not-relevant", new { similar = true }, Ct));
        Assert.Equal("Ignore Fake-chat mentions in #news", similar.GetProperty("rule").GetProperty("description").GetString());
        Assert.Equal(IntakeOutcome.Ignored, (await _host.EmitAsync(Mention(rina.Id, "nr-3", channel: "#news"))).Outcome);
        await _host.AsOrgAsync(async (_, db) =>
        {
            Assert.Equal(WorkStatus.Dropped, (await db.WorkItems.SingleAsync(w => w.Id == two.WorkItemId, Ct)).Status);
            Assert.Equal(IntakeFeedback.NotRelevant, (await db.IncomingSignals.SingleAsync(s => s.Id == one.SignalId, Ct)).Feedback);
        });
    }

    [Fact]
    public async Task Done_in_the_source_suggests_done_and_the_person_confirms()
    {
        factory.NextMondayMorning();
        var oren = await _host.MemberAsync("oren.done@example.com");
        var created = await _host.EmitAsync(Mention(oren.Id, "d-1"));
        var again = await _host.EmitAsync(Mention(oren.Id, "d-1") with { ResolvedInSource = true, ResolvedAt = factory.Clock.GetUtcNow() });
        Assert.True(again.Duplicate);

        var item = await oren.Client.GetFromJsonAsync<JsonElement>($"/api/incoming/{created.SignalId}", Ct);
        Assert.True(item.GetProperty("suggestDone").GetBoolean());
        Assert.True(item.GetProperty("resolvedInSource").GetBoolean());
        await _host.AsOrgAsync(async (_, db) =>
        {
            // Suggested, not done: the person confirms.
            Assert.Equal(WorkStatus.Open, (await db.WorkItems.SingleAsync(w => w.Id == created.WorkItemId, Ct)).Status);
            Assert.True(await db.Alerts.AnyAsync(a => a.UserId == oren.Id && a.Kind == AlertKind.DoneInSource && a.WorkItemId == created.WorkItemId, Ct));
        });

        var tom = await _host.MemberAsync("tom.notyours@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await tom.Client.PostAsync($"/api/incoming/{created.SignalId}/done", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await oren.Client.PostAsync($"/api/incoming/{created.SignalId}/done", null, Ct)).StatusCode);
        Assert.Equal(WorkStatus.Done, (await _host.AsOrgAsync(async (_, db) => await db.WorkItems.SingleAsync(w => w.Id == created.WorkItemId, Ct))).Status);
        Assert.False((await oren.Client.GetFromJsonAsync<JsonElement>($"/api/incoming/{created.SignalId}", Ct)).GetProperty("suggestDone").GetBoolean());

        // Done in the source before Kept saw it open: nothing to plan.
        Assert.Equal(IntakeOutcome.Ignored, (await _host.EmitAsync(Mention(oren.Id, "d-2") with { ResolvedInSource = true })).Outcome);
    }

    [Fact]
    public async Task Nobody_sees_another_members_signals_and_a_manager_sees_only_connected_yes_or_no()
    {
        factory.NextMondayMorning();
        var dana = await _host.LoginAsync(await AdminEmailAsync());
        var maya = await _host.MemberAsync("maya.private@example.com");
        var tom = await _host.MemberAsync("tom.private@example.com");
        await _host.AsOrgAsync(async (_, db) =>
        {
            var team = new Kept.Core.Organisations.Team { Name = "Sales · intake", ManagerId = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct) };
            db.Teams.Add(team);
            db.TeamMembers.Add(new Kept.Core.Organisations.TeamMember { TeamId = team.Id, UserId = maya.Id });
            db.TeamMembers.Add(new Kept.Core.Organisations.TeamMember { TeamId = team.Id, UserId = tom.Id });
        });
        await _host.ConnectChatAsync(maya.Id);
        var secret = await _host.EmitAsync(Mention(maya.Id, "p-1", title: "Salary review for Tom"));

        foreach (var other in new[] { tom.Client, dana })
        {
            Assert.DoesNotContain("Salary review", await other.GetStringAsync("/api/incoming", Ct));
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/incoming/{secret.SignalId}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/incoming/{secret.SignalId}/feedback", new { kind = "notRelevant" }, Ct)).StatusCode);
        }

        // The manager may see the task as a manager does, but not where it came from.
        Assert.Empty((await dana.GetFromJsonAsync<JsonElement>($"/api/tasks/{secret.WorkItemId}/sources", Ct)).EnumerateArray());

        var status = await dana.GetStringAsync("/api/sources/status", Ct);
        Assert.DoesNotContain("Salary", status);
        var json = JsonDocument.Parse(status).RootElement;
        var mayaRow = json.GetProperty("team").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == maya.Id);
        Assert.True(mayaRow.GetProperty("connected").GetProperty(FakeChatConnector.Name).GetBoolean());
        Assert.False(json.GetProperty("team").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == tom.Id).GetProperty("connected").GetProperty(FakeChatConnector.Name).GetBoolean());
        Assert.Equal(["connected", "name", "userId"], mayaRow.EnumerateObject().Select(p => p.Name).Order());
        // A member gets no team list.
        Assert.Empty((await tom.Client.GetFromJsonAsync<JsonElement>("/api/sources/status", Ct)).GetProperty("team").EnumerateArray());
    }

    private async Task<string> AdminEmailAsync()
    {
        await factory.ManagerAsync();
        return "dana@example.com";
    }

    [Fact]
    public async Task A_signup_goes_through_the_sink_to_its_policy_and_its_owner_sees_it()
    {
        factory.NextMondayMorning();
        var admin = await _host.LoginAsync(await AdminEmailAsync());
        var noa = await _host.MemberAsync("noa.signup@example.com");
        var other = await _host.MemberAsync("sam.signup@example.com");
        var created = await IntakeHost.Json(await admin.PostAsJsonAsync("/api/policies", new
        {
            name = "Signups · intake", status = "on", source = "webhook", assignment = "namedPerson", namedUserId = noa.Id, eligibleUserIds = Array.Empty<Guid>(),
            targetMinutes = 60, deadlineMinutes = 24 * 60, clock = "ownerWorkingHours", taskEffortSeconds = 1800, taskMinBlockMinutes = 30, escalation = Array.Empty<object>(),
        }, Ct));
        var path = created.GetProperty("policy").GetProperty("webhookPath").GetString()!;
        var secret = created.GetProperty("webhookSecret").GetString()!;
        var body = JsonSerializer.Serialize(new { id = "lead-9", company = "Lumen Labs", email = "ops@lumen.example" });
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Kept-Signature", "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))));
        Assert.Equal(HttpStatusCode.Accepted, (await _host.App.CreateClient().SendAsync(request, Ct)).StatusCode);

        var signal = await _host.AsOrgAsync(async (_, db) => await db.IncomingSignals.SingleAsync(s => s.Provider == "webhook" && s.ExternalId.EndsWith(":lead-9"), Ct));
        Assert.Equal(((Guid?)null, IntakeOutcome.Created, IntakeDecider.Policy), (signal.UserId, signal.Outcome, signal.DecidedBy));
        Assert.NotNull(signal.TriggerEventId);
        Assert.Contains("response policy: Signups · intake", signal.Reason);

        var mine = (await IncomingAsync(noa.Client)).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == signal.Id);
        Assert.Equal(("Signup · Lumen Labs", true), (mine.GetProperty("work").GetProperty("title").GetString(), mine.GetProperty("work").GetProperty("fromPolicy").GetBoolean()));
        Assert.DoesNotContain("Lumen", await other.Client.GetStringAsync("/api/incoming", Ct));
    }

    [Fact]
    public async Task The_chatbot_can_ask_what_came_in_why_it_was_planned_and_ignore_a_kind()
    {
        factory.NextMondayMorning();
        var (client, id) = await _host.MemberAsync("maya.mcp.intake@example.com");
        var planned = await _host.EmitAsync(Mention(id, "c-1", channel: "#random", title: "Lunch order thread"));
        await _host.EmitAsync(Mention(id, "c-2", actor: new SignalActor("CI", Bot: true), title: "Build passed"));

        await using var mcp = await factory.McpAsync(await client.TokenAsync());
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "incoming_today", "why_planned", "ignore_kind" }, tools);

        var (today, todayError) = await mcp.CallAsync("incoming_today");
        Assert.False(todayError, today);
        Assert.Contains("Today 2 items came in: 1 planned", today);
        Assert.Contains("Lunch order thread", today);

        var (why, whyError) = await mcp.CallAsync("why_planned", new { task = "lunch order" });
        Assert.False(whyError, why);
        Assert.Contains("Mention from Dana in #random", why);

        var (ignore, ignoreError) = await mcp.CallAsync("ignore_kind", new { item = "#random" });
        Assert.False(ignoreError, ignore);
        Assert.Contains("Ignore Fake-chat mentions in #random", ignore);
        Assert.Contains("dropped", ignore);
        Assert.Equal(WorkStatus.Dropped, (await _host.AsOrgAsync(async (_, db) => await db.WorkItems.SingleAsync(w => w.Id == planned.WorkItemId, Ct))).Status);
        Assert.Equal(IntakeOutcome.Ignored, (await _host.EmitAsync(Mention(id, "c-3", channel: "#random"))).Outcome);
    }
}
