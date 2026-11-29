using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kept.Api.Tests;

/// <summary>
/// "Your team &amp; week": in an organisation, what the admin's own team does becomes a real team they manage, with the
/// template's range; the organisation keeps its default range. Picking again updates that same team.
/// </summary>
public sealed class SetupTeamTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (int, int) Range(JsonElement target) => (target.GetProperty("minPercent").GetInt32(), target.GetProperty("maxPercent").GetInt32());

    private static async Task<List<JsonElement>> TeamsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/teams", Ct)).EnumerateArray()];

    [Fact]
    public async Task Picking_a_template_makes_one_team_the_admin_manages_and_picking_again_updates_it()
    {
        var admin = await factory.ManagerAsync();
        Assert.Equal(JsonValueKind.Null, (await admin.GetFromJsonAsync<JsonElement>("/api/setup/team", Ct)).GetProperty("team").ValueKind);

        var saved = await admin.PutAsJsonAsync("/api/setup/team", new { template = "support", name = (string?)null, policies = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var team = await saved.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var teamId = team.GetProperty("id").GetGuid();
        Assert.Equal("Support", team.GetProperty("name").GetString());

        // A real team in Admin → Teams: the admin is its manager and a member.
        var row = Assert.Single(await TeamsAsync(admin), t => t.GetProperty("managerId").ValueKind != JsonValueKind.Null);
        Assert.Equal(teamId, row.GetProperty("id").GetGuid());
        var me = await admin.GetFromJsonAsync<JsonElement>("/api/me", Ct);
        var myId = me.GetProperty("id").GetGuid();
        Assert.Equal(myId, row.GetProperty("managerId").GetGuid());
        Assert.Equal([myId], row.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("id").GetGuid()));
        var mine = Assert.Single(me.GetProperty("teams").EnumerateArray());
        Assert.True(mine.GetProperty("isManager").GetBoolean());
        Assert.Equal("support", me.GetProperty("setup").GetProperty("template").GetString());

        // The template's range is the team's; the organisation keeps the shipped default.
        var targets = (await admin.GetFromJsonAsync<JsonElement>("/api/targets", Ct)).GetProperty("targets").EnumerateArray().ToList();
        Assert.Equal((75, 85), Range(Assert.Single(targets, t => t.GetProperty("scope").GetString() == "organisation")));
        var teamTarget = Assert.Single(targets, t => t.GetProperty("scope").GetString() == "team");
        Assert.Equal(teamId, teamTarget.GetProperty("teamId").GetGuid());
        Assert.Equal((75, 90), Range(teamTarget));
        var policies = (await admin.GetFromJsonAsync<JsonElement>("/api/policies", Ct)).EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        Assert.Contains("Support inbox", policies);

        // Back on the step: another template and a new name update the same team.
        var again = await (await admin.PutAsJsonAsync("/api/setup/team", new { template = "engineering", name = "  Platform  ", policies = false }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((teamId, "Platform"), (again.GetProperty("id").GetGuid(), again.GetProperty("name").GetString()));
        row = Assert.Single(await TeamsAsync(admin), t => t.GetProperty("managerId").ValueKind != JsonValueKind.Null);
        Assert.Equal(teamId, row.GetProperty("id").GetGuid());
        Assert.Equal("Platform", row.GetProperty("name").GetString());
        Assert.Single(row.GetProperty("members").EnumerateArray());
        targets = (await admin.GetFromJsonAsync<JsonElement>("/api/targets", Ct)).GetProperty("targets").EnumerateArray().ToList();
        Assert.Equal((70, 85), Range(Assert.Single(targets, t => t.GetProperty("scope").GetString() == "team")));
        Assert.Equal((75, 85), Range(Assert.Single(targets, t => t.GetProperty("scope").GetString() == "organisation")));

        var view = await admin.GetFromJsonAsync<JsonElement>("/api/setup/team", Ct);
        Assert.Equal((teamId, "Platform"), (view.GetProperty("team").GetProperty("id").GetGuid(), view.GetProperty("team").GetProperty("name").GetString()));

        // Deleted in Admin → Teams: setup starts a new one rather than failing.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/teams/{teamId}", Ct)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await admin.GetFromJsonAsync<JsonElement>("/api/setup/team", Ct)).GetProperty("team").ValueKind);
        var fresh = await (await admin.PutAsJsonAsync("/api/setup/team", new { template = "support", policies = false }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.NotEqual(teamId, fresh.GetProperty("id").GetGuid());
        Assert.Single(await TeamsAsync(admin), t => t.GetProperty("managerId").ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Another_teams_name_is_refused_and_members_and_unknown_templates_are_turned_away()
    {
        var admin = await factory.ManagerAsync();
        (await admin.PostAsJsonAsync("/api/teams", new { name = "Sales", managerId = (Guid?)null }, Ct)).EnsureSuccessStatusCode();

        var taken = await admin.PutAsJsonAsync("/api/setup/team", new { template = "sales", name = "Sales", policies = false }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
        Assert.Contains("name", (await taken.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").EnumerateObject().Select(p => p.Name));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/setup/team", new { template = "nope", policies = false }, Ct)).StatusCode);

        var (member, _) = await factory.MemberAsync("ori.setupteam@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync("/api/setup/team", new { template = "support", policies = false }, Ct)).StatusCode);
    }
}

/// <summary>A solo organisation has no teams: setup makes none, and the template still sets the organisation's range.</summary>
public sealed class SetupTeamSoloTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_solo_organisation_gets_no_team()
    {
        var solo = factory.CreateClient();
        (await solo.PostAsJsonAsync("/api/setup", new
        {
            orgName = "Noa Studio", mode = "solo", displayName = "Noa", email = "noa.solo@example.com",
            password = TestPeople.Password, language = "en", timeZone = "Europe/Malta",
        }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.BadRequest, (await solo.PutAsJsonAsync("/api/setup/team", new { template = "support", policies = false }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await solo.PostAsJsonAsync("/api/templates/teams/support/apply", new { teamId = (Guid?)null, recurring = false, policies = false }, Ct)).StatusCode);

        Assert.Empty((await solo.GetFromJsonAsync<JsonElement>("/api/teams", Ct)).EnumerateArray());
        var org = Assert.Single((await solo.GetFromJsonAsync<JsonElement>("/api/targets", Ct)).GetProperty("targets").EnumerateArray());
        Assert.Equal((75, 90), (org.GetProperty("minPercent").GetInt32(), org.GetProperty("maxPercent").GetInt32()));
    }
}
