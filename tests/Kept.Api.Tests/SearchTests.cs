using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Integrations;
using Kept.Core.People;
using Kept.Core.Planning;

namespace Kept.Api.Tests;

/// <summary>Hybrid search: ranking, Hebrew, and that constants and other people's private items never come back.</summary>
public sealed class SearchTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<JsonElement>> SearchAsync(HttpClient client, string q, string? type = null)
    {
        var url = $"/api/search?q={Uri.EscapeDataString(q)}" + (type is null ? "" : $"&type={type}");
        var result = await client.GetFromJsonAsync<JsonElement>(url, Ct);
        return [.. result.GetProperty("hits").EnumerateArray()];
    }

    private static IEnumerable<string> Titles(IEnumerable<JsonElement> hits) => hits.Select(h => h.GetProperty("title").GetString()!);

    [Fact]
    public async Task Title_matches_rank_above_body_matches_and_unrelated_items_stay_out()
    {
        var (member, _) = await factory.MemberAsync("search-rank@example.com");
        await member.CreateTaskAsync(new { title = "Prepare board slides", notes = "Mention the quarterly audit at the end" });
        await member.CreateTaskAsync(new { title = "Send quarterly audit evidence pack" });
        await member.CreateTaskAsync(new { title = "Book the team offsite" });

        var hits = await SearchAsync(member, "quarterly audit");
        Assert.Equal(["Send quarterly audit evidence pack", "Prepare board slides"], Titles(hits));
        Assert.All(hits, h => Assert.Equal("task", h.GetProperty("type").GetString()));

        // Prefixes and accents: "evid" finds "evidence", "Éxport" finds "export".
        Assert.Contains("Send quarterly audit evidence pack", Titles(await SearchAsync(member, "evid")));
        await member.CreateTaskAsync(new { title = "Export the café ledger" });
        Assert.Contains("Export the café ledger", Titles(await SearchAsync(member, "cafe")));
        Assert.Contains("Export the café ledger", Titles(await SearchAsync(member, "ÉXPORT")));
    }

    [Fact]
    public async Task Hebrew_text_is_found_with_and_without_its_prefixes()
    {
        var (member, _) = await factory.MemberAsync("search-hebrew@example.com");
        await member.CreateTaskAsync(new { title = "סיכום ממצאי הביקורת" });
        await member.CreateTaskAsync(new { title = "להתקשר לספק" });

        var hits = await SearchAsync(member, "ביקורת");
        var hit = Assert.Single(hits);
        Assert.Equal("סיכום ממצאי הביקורת", hit.GetProperty("title").GetString());
        Assert.Equal("he", hit.GetProperty("language").GetString());
        Assert.Equal("סיכום ממצאי הביקורת", Titles(await SearchAsync(member, "והביקורת")).Single());
        Assert.Equal("סיכום ממצאי הביקורת", Titles(await SearchAsync(member, "ממצא")).Single());
        Assert.Equal("להתקשר לספק", Titles(await SearchAsync(member, "ספק")).Single());
    }

    [Fact]
    public async Task Constants_and_other_peoples_private_items_never_come_back()
    {
        var manager = await factory.ManagerAsync();
        var (alice, aliceId) = await factory.MemberAsync("search-alice@example.com");
        var (bob, _) = await factory.MemberAsync("search-bob@example.com");
        await alice.CreateTaskAsync(new { title = "Zephyr salary negotiation notes" });
        await manager.CreateTaskAsync(new { title = "Zephyr unassigned mission", unassigned = true });
        await factory.AsOrgAsync(async (db, org) =>
        {
            db.Constants.Add(new Constant { OwnerId = aliceId, Name = "Zephyr physio appointment", Days = [DayOfWeek.Tuesday], DurationMinutes = 45 });
            await Task.CompletedTask;
        });

        // Bob sees neither Alice's task nor her constant; unassigned missions are everyone's.
        Assert.Equal(["Zephyr unassigned mission"], Titles(await SearchAsync(bob, "zephyr")));
        // Alice sees her own task, never her constant (constants aren't indexed at all).
        var mine = Titles(await SearchAsync(alice, "zephyr")).ToList();
        Assert.Contains("Zephyr salary negotiation notes", mine);
        Assert.DoesNotContain(mine, t => t.Contains("physio"));
        // Managers see the team's tasks (as in the web app), still no constants.
        var managers = Titles(await SearchAsync(manager, "zephyr")).ToList();
        Assert.Contains("Zephyr salary negotiation notes", managers);
        Assert.DoesNotContain(managers, t => t.Contains("physio"));
        Assert.Empty(await SearchAsync(manager, "physio"));

        // Another organisation finds nothing of ours.
        var (outsider, _, _) = await factory.OtherOrgMemberAsync("search-outsider@other.example");
        Assert.Empty(await SearchAsync(outsider, "zephyr"));
    }

    [Fact]
    public async Task Covers_people_linked_items_goals_and_plan_history_with_filters()
    {
        var manager = await factory.ManagerAsync();
        var (member, memberId) = await factory.MemberAsync("search-cover@example.com");
        Guid external = Guid.Empty;
        await factory.AsOrgAsync(async (db, org) =>
        {
            var item = new ExternalItem { Provider = "jira", ExternalId = "FIN-212", Url = "https://jira.example/FIN-212", Title = "Kestrel controls checklist", State = "In progress" };
            db.ExternalItems.Add(item);
            db.Goals.Add(new Goal { OwnerId = memberId, Title = "Close the Kestrel audit" });
            external = item.Id;
            await Task.CompletedTask;
        });
        var task = await member.CreateTaskAsync(new { title = "Kestrel evidence pack", externalItemId = external });
        (await member.PostAsJsonAsync($"/api/tasks/{task}/status", new { status = "dropped", reason = "Waiting on finance" }, Ct)).EnsureSuccessStatusCode();

        var all = await SearchAsync(member, "kestrel");
        var types = all.Select(h => h.GetProperty("type").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "goal", "task", "ticket" }, types);
        var ticket = all.Single(h => h.GetProperty("type").GetString() == "ticket");
        Assert.True(ticket.GetProperty("external").GetBoolean());
        Assert.Equal("jira", ticket.GetProperty("provider").GetString());

        var history = Assert.Single(await SearchAsync(member, "finance", "history"));
        Assert.Equal("Waiting on finance", history.GetProperty("reason").GetString());

        Assert.Contains("search-cover@example.com", Titles(await SearchAsync(manager, "search-cover", "people")));
        Assert.Equal(HttpStatusCode.BadRequest, (await member.GetAsync("/api/search?q=x&type=nope", Ct)).StatusCode);
    }
}
