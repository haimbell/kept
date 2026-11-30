using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kept.Api.Tests;

/// <summary>
/// Where the week starts (issue #80): the organisation's day, set by an admin, is everyone's default, and a person
/// working where the week starts on another day sets their own. Its own fixture: it changes the organisation.
/// </summary>
public sealed class WeekStartTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026.
    private static readonly DateTimeOffset Thursday = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string?> WeekStart(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/week?start=2026-12-03", Ct)).GetProperty("start").GetString();

    private static async Task<JsonElement> Put(HttpClient client, string url, string? day)
    {
        var response = await client.PutAsJsonAsync(url, new { day }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    [Fact]
    public async Task The_organisations_day_is_the_default_and_a_person_can_choose_their_own()
    {
        factory.Clock.Set(Thursday);
        var admin = await factory.ManagerAsync();
        var maya = await factory.MemberAsync("maya.weekstart@example.com");

        // Malta works Monday to Friday, so the company week starts on Monday until an admin says otherwise.
        var start = await maya.Client.GetFromJsonAsync<JsonElement>("/api/week-start", Ct);
        Assert.Equal(JsonValueKind.Null, start.GetProperty("mine").ValueKind);
        Assert.Equal("monday", start.GetProperty("inUse").GetString());
        Assert.Equal("2026-11-30", await WeekStart(maya.Client));

        var org = await Put(admin, "/api/admin/week-start", "sunday");
        Assert.Equal("sunday", org.GetProperty("organisation").GetString());
        Assert.Equal("2026-11-29", await WeekStart(maya.Client));

        // Maya works from Malta for an Israeli company: her week starts on Monday whatever the company's does.
        var mine = await Put(maya.Client, "/api/week-start", "monday");
        Assert.Equal(("monday", "sunday", "monday"),
            (mine.GetProperty("mine").GetString(), mine.GetProperty("organisationInUse").GetString(), mine.GetProperty("inUse").GetString()));
        Assert.Equal("2026-11-30", await WeekStart(maya.Client));
        Assert.Equal("2026-11-29", await WeekStart(admin));

        await Put(maya.Client, "/api/week-start", null);
        Assert.Equal("2026-11-29", await WeekStart(maya.Client));

        await Put(admin, "/api/admin/week-start", null);
        Assert.Equal("2026-11-30", await WeekStart(maya.Client));
    }

    [Fact]
    public async Task Only_an_admin_sets_the_organisations_day()
    {
        var maya = await factory.MemberAsync("maya.notadmin@example.com");

        var response = await maya.Client.PutAsJsonAsync("/api/admin/week-start", new { day = "sunday" }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
