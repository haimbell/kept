using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Alerts;
using Kept.Core.Planning;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Tests;

/// <summary>
/// A task waiting for the person's reply is placed tentatively: its time is held and shown as waiting for them. Accept
/// makes it firm where it is, Pick a time moves it, Can't by then frees the time; urgent work is placed firm at once.
/// </summary>
public sealed class TentativeTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    // Thursday 3 December 2026, 09:00 in Malta (UTC+1).
    private static readonly DateTimeOffset NineLocal = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Local(string hhmm, int day = 0) =>
        new DateTimeOffset(2026, 12, 3 + day, 0, 0, 0, TimeSpan.FromHours(1)).Add(TimeSpan.Parse(hhmm));

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    /// <summary>Dana (the manager) gives the person a task.</summary>
    private static async Task<Guid> GiveAsync(HttpClient dana, Guid to, string title, int minutes, DateTimeOffset? deadline = null)
    {
        var created = await dana.PostAsJsonAsync("/api/tasks", new { title, effortSeconds = minutes * 60, ownerId = to, deadlineAt = deadline, horizon = "thisWeek" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await Json(created)).GetProperty("id").GetGuid();
    }

    private static async Task<List<JsonElement>> BlocksAsync(HttpClient client, Guid task)
    {
        var week = await client.GetFromJsonAsync<JsonElement>("/api/week?start=2026-11-30", Ct);
        return [.. week.GetProperty("days").EnumerateArray().SelectMany(d => d.GetProperty("blocks").EnumerateArray())
            .Where(b => b.GetProperty("task").ValueKind == JsonValueKind.Object && b.GetProperty("task").GetProperty("id").GetGuid() == task)];
    }

    private static bool Waiting(JsonElement block) => block.GetProperty("task").GetProperty("waiting").GetBoolean();

    [Fact]
    public async Task Waiting_work_holds_its_time_tentatively_and_accept_makes_it_firm_where_it_is()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var (maya, mayaId) = await factory.MemberAsync("maya.tentative@example.com");

        var report = await GiveAsync(dana, mayaId, "Q1 partner report draft", 90, deadline: Local("17:00", 1));
        var held = Assert.Single(await BlocksAsync(maya, report));
        Assert.True(Waiting(held));

        // Her own work is firm; so is everything in Dana's own plan.
        var own = (await Json(await maya.PostAsJsonAsync("/api/tasks", new { title = "Inbox zero", effortSeconds = 1800 }, Ct))).GetProperty("id").GetGuid();
        Assert.All(await BlocksAsync(maya, own), b => Assert.False(Waiting(b)));

        // Needs attention says what is held; Accept takes exactly that time.
        var attention = await maya.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        var item = Assert.Single(attention.GetProperty("toAccept").EnumerateArray());
        var heldSpan = Assert.Single(item.GetProperty("held").EnumerateArray());
        Assert.Equal(held.GetProperty("start").GetDateTimeOffset(), heldSpan.GetProperty("start").GetDateTimeOffset());
        var panel = await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{report}/panel", Ct);
        Assert.True(panel.GetProperty("waiting").GetBoolean());

        (await maya.PostAsJsonAsync($"/api/tasks/{report}/commit", new { dueAt = heldSpan.GetProperty("end").GetDateTimeOffset() }, Ct)).EnsureSuccessStatusCode();
        var firm = Assert.Single(await BlocksAsync(maya, report));
        Assert.False(Waiting(firm));
        Assert.Equal(held.GetProperty("start").GetDateTimeOffset(), firm.GetProperty("start").GetDateTimeOffset());
        Assert.False((await maya.GetFromJsonAsync<JsonElement>($"/api/tasks/{report}/panel", Ct)).GetProperty("waiting").GetBoolean());
    }

    [Fact]
    public async Task Pick_a_time_moves_it_there_and_cant_by_then_frees_the_time()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var (tom, tomId) = await factory.MemberAsync("tom.tentative@example.com");

        var deck = await GiveAsync(dana, tomId, "Halden board deck", 60, deadline: Local("17:00", 1));
        Assert.True(Waiting(Assert.Single(await BlocksAsync(tom, deck))));

        // Ending after it's needed is "can't by then", not a time.
        var late = await tom.PostAsJsonAsync($"/api/tasks/{deck}/commit", new { dueAt = Local("17:00", 4), start = Local("16:30", 1) }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);

        (await tom.PostAsJsonAsync($"/api/tasks/{deck}/commit", new { dueAt = Local("16:00", 1), start = Local("15:00", 1), picked = true }, Ct)).EnsureSuccessStatusCode();
        var moved = Assert.Single(await BlocksAsync(tom, deck));
        Assert.Equal(Local("15:00", 1), moved.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(Local("16:00", 1), moved.GetProperty("end").GetDateTimeOffset());
        Assert.True(moved.GetProperty("pinned").GetBoolean());
        Assert.False(Waiting(moved));
        await factory.AsOrgAsync(async (db, _) =>
            Assert.Equal(Local("16:00", 1), (await db.Commitments.SingleAsync(c => c.WorkItemId == deck, Ct)).DueAt));

        var sheet = await GiveAsync(dana, tomId, "Ostra price sheet", 45);
        Assert.Single(await BlocksAsync(tom, sheet));
        Assert.Equal(HttpStatusCode.NoContent, (await tom.PostAsJsonAsync($"/api/tasks/{sheet}/cant-by-then", new { reason = "Waiting on Ostra's volumes" }, Ct)).StatusCode);
        Assert.Empty(await BlocksAsync(tom, sheet));
        await factory.AsOrgAsync(async (db, _) =>
            Assert.Empty(await db.ScheduledBlocks.Where(b => b.WorkItemId == sheet && b.UserId == tomId).ToListAsync(Ct)));
        // Back with Dana, in her own plan, firm.
        Assert.All(await BlocksAsync(dana, sheet), b => Assert.False(Waiting(b)));
    }

    [Fact]
    public async Task Urgent_work_given_to_someone_is_placed_firm_at_once()
    {
        factory.Clock.Set(NineLocal);
        var dana = await factory.ManagerAsync();
        var (noa, noaId) = await factory.MemberAsync("noa.tentative@example.com");

        var signup = await GiveAsync(dana, noaId, "Signup · Lumen Labs", 30, deadline: Local("12:00"));
        await factory.AsOrgAsync((db, _) =>
        {
            db.Alerts.Add(new Alert { UserId = noaId, Kind = AlertKind.PolicyTask, Level = AlertLevel.ActNow, WorkItemId = signup, Text = "Signup · Lumen Labs", CreatedAt = NineLocal });
            return Task.CompletedTask;
        });

        var block = Assert.Single(await BlocksAsync(noa, signup));
        Assert.False(Waiting(block));
        // Still a task to reply to: Needs attention lists it, but it isn't held tentatively.
        var attention = await noa.GetFromJsonAsync<JsonElement>("/api/attention", Ct);
        Assert.Contains(attention.GetProperty("toAccept").EnumerateArray(), x => x.GetProperty("task").GetProperty("id").GetGuid() == signup);
    }
}
