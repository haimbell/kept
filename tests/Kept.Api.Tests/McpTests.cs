using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kept.Core.Planning;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Kept.Api.Tests;

/// <summary>The MCP server over Streamable HTTP: tools as the token's user, auth refusals, OAuth with PKCE, org isolation.</summary>
public sealed class McpTests : IClassFixture<KeptApiFactory>
{
    private readonly KeptApiFactory factory;
    private readonly DateTimeOffset now;

    public McpTests(KeptApiFactory factory)
    {
        this.factory = factory;
        now = factory.NextMondayMorning();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Add_task_needs_why_and_the_card_shows_it_with_where_it_came_from()
    {
        var (member, memberId) = await factory.MemberAsync("mcp-why@example.com");
        await using var mcp = await factory.McpAsync(await member.TokenAsync());

        var (refused, refusedError) = await mcp.CallAsync("add_task", new { title = "Send email to Darren", why = " ", effort_minutes = 15 });
        Assert.True(refusedError, refused);
        Assert.Contains("Ask the person", refused);

        var (badLink, badLinkError) = await mcp.CallAsync("add_task", new { title = "Send email to Darren", why = "Pricing sheet.", effort_minutes = 15, source_url = "javascript:alert(1)" });
        Assert.True(badLinkError, badLink);

        var (added, error) = await mcp.CallAsync("add_task", new
        {
            title = "Send email to Darren", why = "Send Darren the revised pricing sheet; done when he has the new start date.", notes = "He prefers PDF.",
            effort_minutes = 15, source_url = "https://mail.example.com/thread/42",
        });
        Assert.False(error, added);

        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Kept.Infrastructure.Persistence.KeptDbContext>();
            var task = await db.WorkItems.IgnoreQueryFilters().SingleAsync(w => w.OwnerId == memberId && w.Title == "Send email to Darren", Ct);
            Assert.Equal("Send Darren the revised pricing sheet; done when he has the new start date.\n\nHe prefers PDF.", task.Notes);
            Assert.Equal("https://mail.example.com/thread/42", task.SourceUrl);
            id = task.Id;
        }

        var panel = await member.GetFromJsonAsync<JsonElement>($"/api/tasks/{id}/panel", Ct);
        Assert.Equal("mcp", panel.GetProperty("origin").GetString());
        Assert.Equal(JsonValueKind.Null, panel.GetProperty("createdBy").ValueKind);
        Assert.StartsWith("Send Darren", panel.GetProperty("notes").GetString());

        // "Add a line" on the card.
        var saved = await member.PutAsJsonAsync($"/api/tasks/{id}/notes", new { notes = "  Pricing sheet v3 for Halden.  " }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        panel = await member.GetFromJsonAsync<JsonElement>($"/api/tasks/{id}/panel", Ct);
        Assert.Equal("Pricing sheet v3 for Halden.", panel.GetProperty("notes").GetString());
        Assert.Contains(panel.GetProperty("history").EnumerateArray(), h => h.GetProperty("changed").EnumerateArray().Any(c => c.GetString() == "notes"));
    }

    [Fact]
    public async Task Tools_run_as_the_token_user_and_writes_say_where_work_landed()
    {
        var (member, memberId) = await factory.MemberAsync("mcp-writer@example.com");
        await using var mcp = await factory.McpAsync(await member.TokenAsync());

        var tools = await mcp.ListToolsAsync(cancellationToken: Ct);
        Assert.Superset(
            new HashSet<string> { "get_plan", "am_i_overloaded", "add_task", "check_capacity", "reschedule", "update_status", "claim_mission", "search", "team_load", "recap", "explain", "list_missions", "waiting_for_me", "reply_to_task", "set_all_day_blocks", "undo" },
            tools.Select(t => t.Name).ToHashSet());

        var (fit, fitError) = await mcp.CallAsync("check_capacity", new { effort_minutes = 60 });
        Assert.False(fitError, fit);
        Assert.StartsWith("Yes, it fits", fit);

        var (added, error) = await mcp.CallAsync("add_task", new { title = "Send the Ostra renewal quote", why = "Ostra asked for the renewal quote; done when it is sent.", effort_minutes = 60 });
        Assert.False(error, added);
        Assert.StartsWith("Added \"Send the Ostra renewal quote\"", added);
        Assert.Contains("–", added); // a time span: where it landed

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Kept.Infrastructure.Persistence.KeptDbContext>();
            var task = await db.WorkItems.IgnoreQueryFilters().SingleAsync(w => w.Title == "Send the Ostra renewal quote", Ct);
            Assert.Equal(memberId, task.OwnerId);
            Assert.Equal(memberId, task.CreatedById);
            Assert.Equal(3600, task.EffortSeconds);
            Assert.True(await db.ScheduledBlocks.IgnoreQueryFilters().AnyAsync(b => b.WorkItemId == task.Id, Ct));
            var call = await db.McpCalls.IgnoreQueryFilters().Where(c => c.Tool == "add_task" && c.UserId == memberId).SingleAsync(Ct);
            Assert.True(call is { Write: true, Ok: true });
            Assert.True(call.ResponseTokens > 0);
        }

        var (plan, _) = await mcp.CallAsync("get_plan", new { range = "week" });
        Assert.StartsWith("Week of", plan);

        var (done, doneError) = await mcp.CallAsync("update_status", new { task = "Ostra renewal", status = "done" });
        Assert.False(doneError, done);
        Assert.Equal("Marked \"Send the Ostra renewal quote\" done.", done);

        var (missing, missingError) = await mcp.CallAsync("update_status", new { task = "no such thing", status = "done" });
        Assert.True(missingError);
        Assert.Contains("couldn't find", missing);
    }

    [Fact]
    public async Task Moving_past_the_window_needs_a_reason_and_records_it()
    {
        var (member, _) = await factory.MemberAsync("mcp-mover@example.com");
        var tomorrow = now.AddDays(1);
        await member.CreateTaskAsync(new { title = "Brightpath reply draft", effortSeconds = 1800, deadlineAt = tomorrow });
        await using var mcp = await factory.McpAsync(await member.TokenAsync());
        var later = now.AddDays(3).ToString("yyyy-MM-dd");

        var (refused, isError) = await mcp.CallAsync("reschedule", new { task = "Brightpath reply", to = later });
        Assert.True(isError);
        Assert.Contains("Tell me why", refused);

        var (moved, error) = await mcp.CallAsync("reschedule", new { task = "Brightpath reply", to = later, reason = "Waiting on finance" });
        Assert.False(error, moved);
        Assert.Contains("your manager will see the reason", moved);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Kept.Infrastructure.Persistence.KeptDbContext>();
        Assert.True(await db.PlanEvents.IgnoreQueryFilters().AnyAsync(e => e.Kind == PlanEventKind.MovedPastWindow && e.Reason == "Waiting on finance", Ct));
    }

    [Fact]
    public async Task Answers_come_in_the_users_language()
    {
        var (member, memberId) = await factory.MemberAsync("mcp-hebrew@example.com");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Kept.Infrastructure.Persistence.KeptDbContext>();
            await db.Users.Where(u => u.Id == memberId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, "he"), Ct);
        }

        await using var mcp = await factory.McpAsync(await member.TokenAsync());
        var (text, error) = await mcp.CallAsync("add_task", new { title = "להכין סיכום ממצאים", why = "סיכום לישיבת הצוות.", effort_minutes = 30 });
        Assert.False(error, text);
        Assert.StartsWith("נוספה \"להכין סיכום ממצאים\"", text);
        var prompt = await mcp.GetPromptAsync("morning_check_in", cancellationToken: Ct);
        Assert.Contains("ענה בעברית", string.Concat(prompt.Messages.Select(m => (m.Content as TextContentBlock)?.Text)));
        var resource = await mcp.ReadResourceAsync("kept://plan/today", cancellationToken: Ct);
        Assert.NotEmpty(resource.Contents);
    }

    [Fact]
    public async Task Requests_without_a_valid_token_are_refused()
    {
        var anonymous = factory.CreateClient();
        var body = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");
        var response = await anonymous.PostAsync("/mcp", body, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("resource_metadata=", response.Headers.WwwAuthenticate.ToString());

        // The web app's cookie is not a way in.
        var cookie = await factory.ManagerAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await cookie.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"), Ct)).StatusCode);

        var forged = factory.CreateClient();
        forged.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "kept_pat_not-a-real-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await forged.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"), Ct)).StatusCode);

        // A revoked token stops working at once.
        var (member, _) = await factory.MemberAsync("mcp-revoked@example.com");
        var token = await member.TokenAsync();
        var list = await member.GetFromJsonAsync<JsonElement>("/api/mcp/tokens", Ct);
        var id = list.EnumerateArray().Single().GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync($"/api/mcp/tokens/{id}", Ct)).StatusCode);
        var revoked = factory.CreateClient();
        revoked.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await revoked.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Scopes_limit_what_a_token_can_do()
    {
        var (member, _) = await factory.MemberAsync("mcp-readonly@example.com");
        await using var mcp = await factory.McpAsync(await member.TokenAsync("plan:read"));
        var (_, readError) = await mcp.CallAsync("get_plan");
        Assert.False(readError);
        var (text, writeError) = await mcp.CallAsync("add_task", new { title = "Should not exist", why = "A read-only token must not write.", effort_minutes = 10 });
        Assert.True(writeError);
        Assert.Contains("tasks:write", text);

        // Members don't get manager views, whatever the token says.
        var (team, teamError) = await mcp.CallAsync("team_load");
        Assert.True(teamError, team);
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsJsonAsync("/api/mcp/tokens", new { name = "x", scopes = new[] { "plan:read", "manager" } }, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_plan_says_which_all_day_events_block_and_the_chatbot_can_change_it()
    {
        var (member, memberId) = await factory.MemberAsync("mcp-allday@example.com");
        await factory.AsOrgAsync(async (db, org) =>
        {
            var e = new Kept.Core.Calendar.CalendarEvent { OrgId = org, UserId = memberId, Title = "Company offsite", Start = now.AddHours(-6), End = now.AddHours(12), AllDay = true };
            e.Classify();
            db.CalendarEvents.Add(e);
            await Task.CompletedTask;
        });
        await using var mcp = await factory.McpAsync(await member.TokenAsync());

        var (plan, _) = await mcp.CallAsync("get_plan");
        Assert.Contains("All day: Company offsite (doesn't block)", plan);

        var (set, error) = await mcp.CallAsync("set_all_day_blocks", new { @event = "offsite", blocks = "yes" });
        Assert.False(error, set);
        Assert.Contains("now blocks the day", set);
        (plan, _) = await mcp.CallAsync("get_plan");
        Assert.Contains("All day: Company offsite (blocks the day)", plan);

        var (back, _) = await mcp.CallAsync("set_all_day_blocks", new { @event = "offsite", blocks = "calendar" });
        Assert.Contains("follows your calendar and doesn't block", back);
        var (missing, missingError) = await mcp.CallAsync("set_all_day_blocks", new { @event = "no such thing", blocks = "no" });
        Assert.True(missingError, missing);
    }

    [Fact]
    public async Task A_task_someone_gave_you_can_be_seen_and_answered_from_the_chatbot()
    {
        await factory.ManagerAsync();
        var (member, memberId) = await factory.MemberAsync("mcp-given@example.com");
        Guid deck = Guid.Empty, sheet = Guid.Empty;
        await factory.AsOrgAsync(async (db, _) =>
        {
            var dana = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct);
            var a = new WorkItem { Title = "Halden board deck", OwnerId = memberId, CreatedById = dana, EffortSeconds = 3600, CreatedAt = now, UpdatedAt = now };
            var b = new WorkItem { Title = "Ostra price sheet", OwnerId = memberId, CreatedById = dana, EffortSeconds = 1800, CreatedAt = now, UpdatedAt = now };
            db.WorkItems.AddRange(a, b);
            db.ScheduledBlocks.Add(new ScheduledBlock { UserId = memberId, WorkItemId = a.Id, Start = now.AddHours(3), End = now.AddHours(4) });
            (deck, sheet) = (a.Id, b.Id);
        });
        await using var mcp = await factory.McpAsync(await member.TokenAsync());

        var (waiting, error) = await mcp.CallAsync("waiting_for_me");
        Assert.False(error, waiting);
        Assert.StartsWith("2 tasks waiting for your reply:", waiting);
        Assert.Contains("\"Halden board deck\" from Dana Levi, held for you until", waiting);
        Assert.Contains("\"Ostra price sheet\" from Dana Levi, not in your plan yet", waiting);

        // The plan says which time is only held.
        var (plan, _) = await mcp.CallAsync("get_plan");
        Assert.Contains("Halden board deck (held for you, waiting for your reply)", plan);

        var (noReason, noReasonError) = await mcp.CallAsync("reply_to_task", new { task = "Ostra price sheet", reply = "cant_by_then" });
        Assert.True(noReasonError, noReason);
        var (back, backError) = await mcp.CallAsync("reply_to_task", new { task = "Ostra price sheet", reply = "cant_by_then", reason = "Waiting on Ostra's volumes" });
        Assert.False(backError, back);
        Assert.Equal("Okay: \"Ostra price sheet\" goes back to Dana Levi with your reason.", back);
        var (accepted, acceptError) = await mcp.CallAsync("reply_to_task", new { task = "Halden board deck", reply = "accept" });
        Assert.False(acceptError, accepted);
        Assert.StartsWith("Accepted \"Halden board deck\", by ", accepted);

        var (none, _) = await mcp.CallAsync("waiting_for_me");
        Assert.Equal("Nothing is waiting for your reply.", none);
        await factory.AsOrgAsync(async (db, _) =>
        {
            Assert.Equal("chat", (await db.TaskAcceptances.SingleAsync(x => x.WorkItemId == deck, Ct)).SeenVia);
            Assert.Equal(now.AddHours(4), (await db.Commitments.SingleAsync(c => c.WorkItemId == deck, Ct)).DueAt);
            Assert.NotEqual(memberId, (await db.WorkItems.SingleAsync(w => w.Id == sheet, Ct)).OwnerId);
        });
    }

    [Fact]
    public async Task Each_org_sees_only_its_own_work()
    {
        var manager = await factory.ManagerAsync();
        var ours = await manager.CreateTaskAsync(new { title = "Halden confidential pricing review", effortSeconds = 1800 });
        var (other, otherOrg, otherUser) = await factory.OtherOrgMemberAsync("mcp-outsider@other.example");
        await using var mcp = await factory.McpAsync(await other.TokenAsync());

        var (found, _) = await mcp.CallAsync("search", new { query = "confidential pricing" });
        Assert.DoesNotContain("Halden", found);
        var (byId, byIdError) = await mcp.CallAsync("update_status", new { task = ours.ToString(), status = "done" });
        Assert.True(byIdError, byId);
        var (claim, claimError) = await mcp.CallAsync("claim_mission", new { task = ours.ToString() });
        Assert.True(claimError, claim);

        // Their own writes land in their own org.
        var (added, error) = await mcp.CallAsync("add_task", new { title = "Outsider's own task", why = "Their own work, in their own org.", effort_minutes = 20 });
        Assert.False(error, added);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Kept.Infrastructure.Persistence.KeptDbContext>();
        var task = await db.WorkItems.IgnoreQueryFilters().SingleAsync(w => w.Title == "Outsider's own task", Ct);
        Assert.Equal(otherOrg, task.OrgId);
        Assert.Equal(otherUser, task.OwnerId);
        Assert.Equal(WorkStatus.Open, (await db.WorkItems.IgnoreQueryFilters().SingleAsync(w => w.Id == ours, Ct)).Status);
    }

    [Fact]
    public async Task OAuth_with_dynamic_registration_and_PKCE_issues_tokens_that_work_and_can_be_revoked()
    {
        var anonymous = factory.CreateClient();
        var resource = await anonymous.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource", Ct);
        Assert.EndsWith("/mcp", resource.GetProperty("resource").GetString());
        var server = await anonymous.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server", Ct);
        Assert.Contains("S256", server.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(x => x.GetString()));

        const string redirect = "http://127.0.0.1:33418/callback";
        var registered = await anonymous.PostAsJsonAsync("/oauth/register", new { client_name = "Claude Code", redirect_uris = new[] { redirect } }, Ct);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var clientId = (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("client_id").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest,
            (await anonymous.PostAsJsonAsync("/oauth/register", new { client_name = "Bad", redirect_uris = new[] { "http://evil.example/cb" } }, Ct)).StatusCode);

        // Sign in as a member, without following redirects.
        await factory.MemberAsync("mcp-oauth@example.com");
        var browser = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await browser.PostAsJsonAsync("/api/auth/login", new { email = "mcp-oauth@example.com", password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();

        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var authorize = QueryHelpers.AddQueryString("/oauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirect, ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256", ["state"] = "xyz", ["scope"] = "plan:read tasks:write",
        });
        var consent = await browser.GetStringAsync(authorize, Ct);
        Assert.Contains("Connect Claude Code to Kept?", consent);
        var ticket = System.Text.RegularExpressions.Regex.Match(consent, "name=\"ticket\" value=\"([^\"]+)\"").Groups[1].Value;
        var approved = await browser.PostAsync("/oauth/authorize",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["ticket"] = WebUtility.HtmlDecode(ticket), ["decision"] = "allow" }), Ct);
        Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        var location = approved.Headers.Location!;
        Assert.StartsWith(redirect, location.ToString());
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("xyz", query["state"]);
        var code = query["code"].ToString();

        async Task<HttpResponseMessage> Token(Dictionary<string, string> form) =>
            await anonymous.PostAsync("/oauth/token", new FormUrlEncodedContent(form), Ct);
        var wrongVerifier = await Token(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId,
            ["code_verifier"] = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)) });
        Assert.Equal(HttpStatusCode.BadRequest, wrongVerifier.StatusCode);

        var issued = await Token(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId, ["code_verifier"] = verifier });
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var tokens = await issued.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var access = tokens.GetProperty("access_token").GetString()!;
        var refresh = tokens.GetProperty("refresh_token").GetString()!;

        var replay = await Token(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["client_id"] = clientId, ["code_verifier"] = verifier });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        await using (var mcp = await factory.McpAsync(access))
        {
            var (plan, error) = await mcp.CallAsync("get_plan");
            Assert.False(error, plan);
        }

        // Refresh rotates: the old refresh token is spent.
        var refreshed = await Token(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = clientId });
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var again = await Token(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = clientId });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        // The person sees the client and can revoke it; its access token stops working.
        var clients = await browser.GetFromJsonAsync<JsonElement>("/api/mcp/clients", Ct);
        var grant = clients.EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Claude Code").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await browser.DeleteAsync($"/api/mcp/clients/{grant}", Ct)).StatusCode);
        var cut = factory.CreateClient();
        cut.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await refreshed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("access_token").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await cut.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Signed_out_authorize_bounces_through_sign_in()
    {
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var registered = await anonymous.PostAsJsonAsync("/oauth/register", new { client_name = "claude.ai", redirect_uris = new[] { "https://claude.ai/api/mcp/auth_callback" } }, Ct);
        var clientId = (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("client_id").GetString()!;
        var url = QueryHelpers.AddQueryString("/oauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = "https://claude.ai/api/mcp/auth_callback",
            ["code_challenge"] = "abc", ["code_challenge_method"] = "S256",
        });
        var hop = await anonymous.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, hop.StatusCode);
        Assert.Contains("hop=1", await hop.Content.ReadAsStringAsync(Ct));
        var login = await anonymous.GetAsync(url + "&hop=1", Ct);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith("/login?next=", login.Headers.Location!.ToString());
    }
}
