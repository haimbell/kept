using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kept.Api.Tests;

/// <summary>A fresh install is usable at once: setup seeds the org-wide range and the default policies, in the org's language.</summary>
public sealed class TemplateDefaultsTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The setup admin of a Hebrew organisation.</summary>
    private async Task<HttpClient> HebrewAdminAsync()
    {
        var client = factory.CreateClient();
        var setup = await client.PostAsJsonAsync("/api/setup", new
        {
            orgName = "חלדן", mode = "organisation", displayName = "דנה לוי", email = "dana.he@example.com",
            password = TestPeople.Password, language = "he", timeZone = "Asia/Jerusalem",
        }, Ct);
        if (setup.StatusCode == HttpStatusCode.Conflict)
        {
            (await client.PostAsJsonAsync("/api/auth/login", new { email = "dana.he@example.com", password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        }

        return client;
    }

    [Fact]
    public async Task Setup_seeds_the_org_range_and_the_default_policies_in_the_org_language()
    {
        var admin = await HebrewAdminAsync();

        var targets = await admin.GetFromJsonAsync<JsonElement>("/api/targets", Ct);
        var org = Assert.Single(targets.GetProperty("targets").EnumerateArray(), t => t.GetProperty("scope").GetString() == "organisation");
        Assert.Equal((75, 85), (org.GetProperty("minPercent").GetInt32(), org.GetProperty("maxPercent").GetInt32()));
        Assert.StartsWith("ברירת המחדל של Kept", org.GetProperty("note").GetString());

        var policies = (await admin.GetFromJsonAsync<JsonElement>("/api/policies", Ct)).EnumerateArray().ToList();
        Assert.Equal(["אימייל מלקוח מפתח", "אימייל מלקוח", "הודעת Slack שמחכה"], policies.Select(p => p.GetProperty("name").GetString()));
        Assert.All(policies, p => Assert.Equal("on", p.GetProperty("status").GetString()));
        Assert.Equal(["mailbox", "mailbox", "slack"], policies.Select(p => p.GetProperty("source").GetString()));
        var key = policies[0];
        Assert.Equal(("Key", "crmOwner", 120, 240, "businessDays"), (key.GetProperty("clientTier").GetString(), key.GetProperty("assignment").GetString(),
            key.GetProperty("targetMinutes").GetInt32(), key.GetProperty("deadlineMinutes").GetInt32(), key.GetProperty("clock").GetString()));

        // The key-client tier is offered as a choice for tier rules right away.
        var options = await admin.GetFromJsonAsync<JsonElement>("/api/policies/options", Ct);
        Assert.Contains("Key", options.GetProperty("tiers").EnumerateArray().Select(t => t.GetString()));

        // A default policy is an ordinary one: it can be deleted.
        var slack = policies[2].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/policies/{slack}", Ct)).StatusCode);
        var catalog = await admin.GetFromJsonAsync<JsonElement>("/api/templates", Ct);
        var applied = catalog.GetProperty("policies").EnumerateArray().ToDictionary(p => p.GetProperty("key").GetString()!, p => p.GetProperty("applied").GetBoolean());
        Assert.Equal(new Dictionary<string, bool>
        {
            ["key-client-email"] = true, ["any-client-email"] = true, ["support-inbox"] = false, ["signup-outreach"] = false, ["slack-waiting"] = false,
        }, applied);
    }

    [Fact]
    public async Task The_catalog_is_in_the_callers_language_unless_another_is_asked_for()
    {
        var admin = await HebrewAdminAsync();

        var he = await admin.GetFromJsonAsync<JsonElement>("/api/templates", Ct);
        var engineering = he.GetProperty("teams").EnumerateArray().Single(t => t.GetProperty("key").GetString() == "engineering");
        Assert.Equal("פיתוח", engineering.GetProperty("name").GetString());
        Assert.Equal((70, 85), (engineering.GetProperty("targetMin").GetInt32(), engineering.GetProperty("targetMax").GetInt32()));
        Assert.Contains("תקלות", engineering.GetProperty("targetNote").GetString());
        Assert.Equal("סקירת קוד", engineering.GetProperty("recurring")[0].GetProperty("title").GetString());
        Assert.Equal(["deep-work", "lunch", "learning-time"], engineering.GetProperty("constants").EnumerateArray().Select(c => c.GetProperty("key").GetString()));
        Assert.Equal(["slack-waiting"], engineering.GetProperty("policies").EnumerateArray().Select(c => c.GetString()));

        var lunch = he.GetProperty("constants").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "lunch");
        Assert.Equal(("ארוחת צהריים", 45, "12:00", "14:00"), (lunch.GetProperty("name").GetString(), lunch.GetProperty("durationMinutes").GetInt32(),
            lunch.GetProperty("windowStart").GetString(), lunch.GetProperty("windowEnd").GetString()));
        // The org is in Israel and the admin hasn't saved their hours: the days follow its usual week, Sunday to Thursday.
        Assert.Equal(["sunday", "monday", "tuesday", "wednesday", "thursday"], lunch.GetProperty("days").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(JsonValueKind.Null, lunch.GetProperty("dayPattern").GetProperty("picks").ValueKind);
        var gym = he.GetProperty("constants").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "gym");
        Assert.Equal(JsonValueKind.Null, gym.GetProperty("windowStart").ValueKind);

        var support = he.GetProperty("policies").EnumerateArray().Single(p => p.GetProperty("key").GetString() == "support-inbox");
        Assert.Equal("תיבת התמיכה", support.GetProperty("name").GetString());
        Assert.Equal("תיבת התמיכה", support.GetProperty("fields").GetProperty("name").GetString());
        Assert.Equal(("sharedInbox", "leastLoaded", 60, 240), (support.GetProperty("fields").GetProperty("source").GetString(),
            support.GetProperty("fields").GetProperty("assignment").GetString(), support.GetProperty("fields").GetProperty("targetMinutes").GetInt32(),
            support.GetProperty("fields").GetProperty("deadlineMinutes").GetInt32()));

        var en = await admin.GetFromJsonAsync<JsonElement>("/api/templates?lang=en", Ct);
        Assert.Equal(["Engineering", "Support", "Customer Success", "Sales", "Marketing", "Operations", "Finance"],
            en.GetProperty("teams").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Equal("Lunch", en.GetProperty("constants")[0].GetProperty("name").GetString());
        Assert.Equal("Support inbox", en.GetProperty("policies").EnumerateArray().Single(p => p.GetProperty("key").GetString() == "support-inbox").GetProperty("name").GetString());

        // An unknown language falls back to the person's own.
        var fr = await admin.GetFromJsonAsync<JsonElement>("/api/templates?lang=fr", Ct);
        Assert.Equal("פיתוח", fr.GetProperty("teams")[0].GetProperty("name").GetString());
    }
}

/// <summary>Adding from templates: policies (admins), team templates (managers), constants (anyone, for themselves). Twice changes nothing.</summary>
public sealed class TemplateApplyTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object? body, HttpStatusCode expected)
    {
        var response = body is null ? await client.PostAsync(path, null, Ct) : await client.PostAsJsonAsync(path, body, Ct);
        Assert.Equal(expected, response.StatusCode);
        return response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NoContent ? await response.Content.ReadFromJsonAsync<JsonElement>(Ct) : default;
    }

    [Fact]
    public async Task A_policy_template_becomes_an_ordinary_policy_once()
    {
        var admin = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.policies@example.com");

        var created = await PostAsync(admin, "/api/templates/policies/support-inbox", null, HttpStatusCode.Created);
        Assert.Equal(("Support inbox", "on", "sharedInbox", "leastLoaded", 60, 240), (created.GetProperty("name").GetString(), created.GetProperty("status").GetString(),
            created.GetProperty("source").GetString(), created.GetProperty("assignment").GetString(), created.GetProperty("targetMinutes").GetInt32(),
            created.GetProperty("deadlineMinutes").GetInt32()));
        var again = await PostAsync(admin, "/api/templates/policies/support-inbox", null, HttpStatusCode.OK);
        Assert.Equal(created.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());

        // A webhook template has its URL; the secret is made when asked for, and until then the hook refuses every call.
        // The team-template test in this class may have added it already (Sales includes it), so start from none.
        var earlier = (await admin.GetFromJsonAsync<JsonElement>("/api/policies", Ct)).EnumerateArray()
            .Where(p => p.TryGetProperty("webhookPath", out var path) && path.ValueKind == JsonValueKind.String && path.GetString()!.EndsWith("/new-signup-outreach", StringComparison.Ordinal));
        foreach (var p in earlier)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/policies/{p.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        }

        var hook = await PostAsync(admin, "/api/templates/policies/signup-outreach", null, HttpStatusCode.Created);
        Assert.Equal("/api/hooks/signup/new-signup-outreach", hook.GetProperty("webhookPath").GetString());
        Assert.False(hook.GetProperty("hasWebhookSecret").GetBoolean());

        var policies = (await admin.GetFromJsonAsync<JsonElement>("/api/policies", Ct)).EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Single(policies, n => n == "Support inbox");

        // Deleted, it can be added again.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/policies/{created.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        await PostAsync(admin, "/api/templates/policies/support-inbox", null, HttpStatusCode.Created);

        await PostAsync(maya.Client, "/api/templates/policies/support-inbox", null, HttpStatusCode.Forbidden);
        await PostAsync(admin, "/api/templates/policies/nope", null, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_team_template_sets_the_range_adds_recurring_work_and_policies_once()
    {
        var admin = await factory.ManagerAsync();
        var me = await admin.GetFromJsonAsync<JsonElement>("/api/me", Ct);
        var team = await PostAsync(admin, "/api/teams", new { name = "Sales", managerId = me.GetProperty("id").GetGuid() }, HttpStatusCode.Created);
        var teamId = team.GetProperty("id").GetGuid();

        var body = new { teamId, recurring = true, policies = true };
        await PostAsync(admin, "/api/templates/teams/sales/apply", body, HttpStatusCode.NoContent);
        await PostAsync(admin, "/api/templates/teams/sales/apply", body, HttpStatusCode.NoContent);

        var targets = await admin.GetFromJsonAsync<JsonElement>("/api/targets", Ct);
        var range = Assert.Single(targets.GetProperty("targets").EnumerateArray(), t => t.GetProperty("scope").GetString() == "team");
        Assert.Equal((teamId, 75, 85), (range.GetProperty("teamId").GetGuid(), range.GetProperty("minPercent").GetInt32(), range.GetProperty("maxPercent").GetInt32()));
        Assert.StartsWith("Kept's default range", range.GetProperty("note").GetString());

        var week = await admin.GetFromJsonAsync<JsonElement>("/api/setup/week", Ct);
        var recurring = week.GetProperty("recurring").EnumerateArray().Select(r => (r.GetProperty("title").GetString(), r.GetProperty("minHours").GetDecimal(), r.GetProperty("maxHours").GetDecimal())).ToList();
        Assert.Single(recurring, r => r == ("CRM upkeep", 1m, 2m));
        Assert.Single(recurring, r => r.Item1 == "Pipeline review");
        // Client check-ins need the CRM to name real clients: without one it is not added, rather than an empty box.
        Assert.DoesNotContain(recurring, r => r.Item1 == "Client check-ins");
        Assert.Equal("Updating deals, contacts and notes in the CRM.",
            week.GetProperty("recurring").EnumerateArray().Single(r => r.GetProperty("title").GetString() == "CRM upkeep").GetProperty("note").GetString());

        var policies = (await admin.GetFromJsonAsync<JsonElement>("/api/policies", Ct)).EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Single(policies, n => n == "New signup outreach");
        Assert.Single(policies, n => n == "Key client email");

        // Without a team it is the organisation's range, still one row.
        await PostAsync(admin, "/api/templates/teams/engineering/apply", new { recurring = false, policies = false }, HttpStatusCode.NoContent);
        targets = await admin.GetFromJsonAsync<JsonElement>("/api/targets", Ct);
        var org = Assert.Single(targets.GetProperty("targets").EnumerateArray(), t => t.GetProperty("scope").GetString() == "organisation");
        Assert.Equal((70, 85), (org.GetProperty("minPercent").GetInt32(), org.GetProperty("maxPercent").GetInt32()));
        week = await admin.GetFromJsonAsync<JsonElement>("/api/setup/week", Ct);
        Assert.DoesNotContain(week.GetProperty("recurring").EnumerateArray(), r => r.GetProperty("title").GetString() == "Code review");

        var maya = await factory.MemberAsync("maya.teams@example.com");
        await PostAsync(maya.Client, "/api/templates/teams/sales/apply", body, HttpStatusCode.Forbidden);
        await PostAsync(admin, "/api/templates/teams/nope/apply", body, HttpStatusCode.NotFound);
        await PostAsync(admin, "/api/templates/teams/sales/apply", new { teamId = Guid.NewGuid(), recurring = false, policies = false }, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_constant_template_is_added_for_the_caller_once_and_stays_theirs()
    {
        var maya = await factory.MemberAsync("maya.constants@example.com");

        var lunch = await PostAsync(maya.Client, "/api/templates/constants/lunch", null, HttpStatusCode.Created);
        Assert.Equal(("Lunch", 45, "12:00:00", "14:00:00", "unnamed"), (lunch.GetProperty("name").GetString(), lunch.GetProperty("durationMinutes").GetInt32(),
            lunch.GetProperty("windowStart").GetString(), lunch.GetProperty("windowEnd").GetString(), lunch.GetProperty("managerSees").GetString()));
        var again = await PostAsync(maya.Client, "/api/templates/constants/lunch", null, HttpStatusCode.OK);
        Assert.Equal(lunch.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());

        // A suggestion only a team template offers works the same.
        await PostAsync(maya.Client, "/api/templates/constants/deep-work", null, HttpStatusCode.Created);

        var mine = (await maya.Client.GetFromJsonAsync<JsonElement>("/api/constants", Ct)).GetProperty("mine").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
        Assert.Equal(["Deep work", "Lunch"], mine);

        // Nobody else got it.
        var admin = await factory.ManagerAsync();
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>("/api/constants", Ct)).GetProperty("mine").EnumerateArray());

        await PostAsync(maya.Client, "/api/templates/constants/nope", null, HttpStatusCode.NotFound);
    }

    private static string[] Days(JsonElement constant) => [.. constant.GetProperty("days").EnumerateArray().Select(d => d.GetString()!)];

    [Fact]
    public async Task Constants_from_templates_land_on_the_persons_own_working_days()
    {
        var noa = await factory.MemberAsync("noa.sunday@example.com");
        var week = Enum.GetValues<DayOfWeek>().Where(d => d is not (DayOfWeek.Friday or DayOfWeek.Saturday))
            .Select(d => new { day = d.ToString().ToLowerInvariant(), start = "08:30:00", end = "17:00:00" }).ToArray();
        Assert.Equal(HttpStatusCode.OK, (await noa.Client.PutAsJsonAsync("/api/working-hours", new { periods = week }, Ct)).StatusCode);

        // The catalog shows them on her days…
        var catalog = await noa.Client.GetFromJsonAsync<JsonElement>("/api/templates", Ct);
        var offered = catalog.GetProperty("constants").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!);
        Assert.Equal(["sunday", "monday", "tuesday", "wednesday", "thursday"], Days(offered["lunch"]));
        Assert.Equal(["sunday", "tuesday"], Days(offered["gym"]));
        Assert.Equal(["wednesday"], Days(offered["learning-time"]));

        // …and adds them there: every working day, the week's first and third, the second-to-last, all but the last.
        Assert.Equal(["sunday", "monday", "tuesday", "wednesday", "thursday"], Days(await PostAsync(noa.Client, "/api/templates/constants/lunch", null, HttpStatusCode.Created)));
        Assert.Equal(["sunday", "tuesday"], Days(await PostAsync(noa.Client, "/api/templates/constants/gym", null, HttpStatusCode.Created)));
        Assert.Equal(["wednesday"], Days(await PostAsync(noa.Client, "/api/templates/constants/learning-time", null, HttpStatusCode.Created)));
        Assert.Equal(["sunday", "monday", "tuesday", "wednesday"], Days(await PostAsync(noa.Client, "/api/templates/constants/deep-work", null, HttpStatusCode.Created)));

        // Someone on Monday to Friday (this org is in Malta) gets the same suggestions on their own week.
        var tom = await factory.MemberAsync("tom.monday@example.com");
        Assert.Equal(["monday", "wednesday"], Days(await PostAsync(tom.Client, "/api/templates/constants/gym", null, HttpStatusCode.Created)));
        Assert.Equal(["thursday"], Days(await PostAsync(tom.Client, "/api/templates/constants/learning-time", null, HttpStatusCode.Created)));
        Assert.Equal(["monday", "tuesday", "wednesday", "thursday"], Days(await PostAsync(tom.Client, "/api/templates/constants/deep-work", null, HttpStatusCode.Created)));
    }
}
