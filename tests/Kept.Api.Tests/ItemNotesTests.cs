using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.Planning;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>
/// Recurring work and constants say what they are for: a note and a link, owner only, set on their own call; and the
/// template's client check-ins only appear once a CRM can name the clients.
/// </summary>
public sealed class ItemNotesTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recurring_work_and_constants_take_a_note_and_a_link_for_their_owner_only()
    {
        var (maya, mayaId) = await factory.MemberAsync("maya.notes@example.com");
        var (tom, _) = await factory.MemberAsync("tom.notes@example.com");
        var recurringId = Guid.Empty;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
            var org = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
            using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(org))
            {
                var row = new RecurringWork { OrgId = org, OwnerId = mayaId, Title = "Client check-ins", MinMinutes = 60, TargetMinutes = 90, MaxMinutes = 120 };
                db.RecurringWork.Add(row);
                await db.SaveChangesAsync(Ct);
                recurringId = row.Id;
            }
        }

        var list = await maya.GetFromJsonAsync<JsonElement>("/api/recurring", Ct);
        var empty = Assert.Single(list.EnumerateArray());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("note").ValueKind);

        var set = await maya.PutAsJsonAsync($"/api/recurring/{recurringId}/details", new { note = "  Brightpath and Lumen Labs  ", link = "https://crm.example.com/view/1" }, Ct);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var saved = await set.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("Brightpath and Lumen Labs", "https://crm.example.com/view/1"), (saved.GetProperty("note").GetString(), saved.GetProperty("link").GetString()));

        Assert.Equal(HttpStatusCode.BadRequest, (await maya.PutAsJsonAsync($"/api/recurring/{recurringId}/details", new { note = "x", link = "javascript:alert(1)" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await maya.PutAsJsonAsync($"/api/recurring/{recurringId}/details", new { note = new string('a', 501), link = (string?)null }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tom.PutAsJsonAsync($"/api/recurring/{recurringId}/details", new { note = "mine now", link = (string?)null }, Ct)).StatusCode);
        Assert.Empty((await tom.GetFromJsonAsync<JsonElement>("/api/recurring", Ct)).EnumerateArray());

        // Remove it: it stops (kept inactive), and the list no longer has it.
        Assert.Equal(HttpStatusCode.NotFound, (await tom.DeleteAsync($"/api/recurring/{recurringId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await maya.DeleteAsync($"/api/recurring/{recurringId}", Ct)).StatusCode);
        Assert.Empty((await maya.GetFromJsonAsync<JsonElement>("/api/recurring", Ct)).EnumerateArray());

        // A constant: the note and link sit on their own call, so saving its time never clears them.
        var created = await (await maya.PostAsJsonAsync("/api/constants",
            new { name = "Gym", days = new[] { "monday" }, durationMinutes = 60, managerSees = "busy" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await maya.PutAsJsonAsync($"/api/constants/{id}/details", new { note = "Spin class", link = "https://gym.example/timetable" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await maya.PutAsJsonAsync($"/api/constants/{id}", new { name = "Gym", days = new[] { "monday", "wednesday" }, durationMinutes = 60, managerSees = "busy" }, Ct)).StatusCode);
        var mine = Assert.Single((await maya.GetFromJsonAsync<JsonElement>("/api/constants", Ct)).GetProperty("mine").EnumerateArray());
        Assert.Equal(("Spin class", "https://gym.example/timetable"), (mine.GetProperty("note").GetString(), mine.GetProperty("link").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await tom.PutAsJsonAsync($"/api/constants/{id}/details", new { note = "x", link = (string?)null }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Client_check_ins_are_offered_only_with_a_CRM_and_every_suggestion_says_what_it_is()
    {
        var admin = await factory.ManagerAsync();
        async Task<List<JsonElement>> SalesAsync() =>
            [.. (await admin.GetFromJsonAsync<JsonElement>("/api/templates", Ct)).GetProperty("teams").EnumerateArray()
                .Single(t => t.GetProperty("key").GetString() == "sales").GetProperty("recurring").EnumerateArray()];

        var without = await SalesAsync();
        Assert.DoesNotContain(without, r => r.GetProperty("title").GetString() == "Client check-ins");
        Assert.All(without, r => Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("note").GetString())));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
            var org = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
            var dana = await db.Users.Where(u => u.Email == "dana@example.com").Select(u => u.Id).SingleAsync(Ct);
            using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(org))
            {
                db.Connections.Add(new Connection { OrgId = org, Provider = "twenty", Scope = ConnectionScope.Org, ConnectedById = dana, DisplayName = "Twenty CRM" });
                await db.SaveChangesAsync(Ct);
            }
        }

        var with = await SalesAsync();
        var checkIns = Assert.Single(with, r => r.GetProperty("title").GetString() == "Client check-ins");
        Assert.Contains("Clients", checkIns.GetProperty("note").GetString());
    }
}
