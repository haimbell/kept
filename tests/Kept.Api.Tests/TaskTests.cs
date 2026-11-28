using System.Net;
using System.Net.Http.Json;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

public sealed class TaskTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private sealed record TaskView(Guid Id, string Title, int Priority, int EffortSeconds, string Status, string[] Tags, Guid? OwnerId, DateTimeOffset? CompletedAt);
    private sealed record Event(string Kind, string[] Changed, string? Reason);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Created_task_is_mine_and_listed_by_priority()
    {
        var dana = await ManagerAsync();
        await CreateAsync(dana, new { title = "Reply to Adèle", priority = 9, effortSeconds = 180, tags = new[] { "client", "client " } });
        await CreateAsync(dana, new { title = "Write the Q1 plan", priority = 4, effortSeconds = 1800 });

        var mine = await dana.GetFromJsonAsync<TaskView[]>("/api/tasks", Ct);
        Assert.Equal(["Reply to Adèle", "Write the Q1 plan"], mine!.Where(t => t.Title is "Reply to Adèle" or "Write the Q1 plan").Select(t => t.Title));
        var reply = mine!.First(t => t.Title == "Reply to Adèle");
        Assert.Equal(180, reply.EffortSeconds);
        Assert.Equal(["client"], reply.Tags);
    }

    [Fact]
    public async Task Invalid_fields_are_rejected()
    {
        var dana = await ManagerAsync();
        var response = await dana.PostAsJsonAsync("/api/tasks", new { title = " ", priority = 11, effortSeconds = -1, sourceUrl = "javascript:alert(1)" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        foreach (var field in new[] { "title", "priority", "effortSeconds", "sourceUrl" })
        {
            Assert.Contains($"\"{field}\"", body);
        }
    }

    [Fact]
    public async Task Members_cannot_see_or_edit_each_others_tasks_but_managers_can_see_all()
    {
        var dana = await ManagerAsync();
        var omer = await MemberAsync("omer@example.com");
        var noa = await MemberAsync("noa@example.com");
        var omers = await CreateAsync(omer, new { title = "Omer's private follow-up" });

        Assert.Equal(HttpStatusCode.NotFound, (await noa.GetAsync($"/api/tasks/{omers.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await noa.PostAsJsonAsync($"/api/tasks/{omers.Id}/status", new { status = "done" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noa.GetAsync("/api/tasks?scope=all", Ct)).StatusCode);
        Assert.Contains((await dana.GetFromJsonAsync<TaskView[]>("/api/tasks?scope=all", Ct))!, t => t.Id == omers.Id);
    }

    [Fact]
    public async Task Unassigned_mission_goes_to_the_first_claimer_only()
    {
        var dana = await ManagerAsync();
        var omer = await MemberAsync("omer.claim@example.com");
        var noa = await MemberAsync("noa.claim@example.com");
        var mission = await CreateAsync(dana, new { title = "Call back the new signup", unassigned = true });
        Assert.Null(mission.OwnerId);
        Assert.Contains((await noa.GetFromJsonAsync<TaskView[]>("/api/tasks?scope=unassigned", Ct))!, t => t.Id == mission.Id);

        var results = await Task.WhenAll(
            omer.PostAsync($"/api/tasks/{mission.Id}/claim", null, Ct),
            noa.PostAsync($"/api/tasks/{mission.Id}/claim", null, Ct));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).Order());
        var winner = await results.Single(r => r.IsSuccessStatusCode).Content.ReadFromJsonAsync<TaskView>(Ct);
        Assert.NotNull(winner!.OwnerId);
    }

    [Fact]
    public async Task Every_change_is_logged()
    {
        var dana = await ManagerAsync();
        var task = await CreateAsync(dana, new { title = "Draft offer", priority = 5 });

        (await dana.PutAsJsonAsync($"/api/tasks/{task.Id}", new { title = "Draft offer for Halden", priority = 7 }, Ct)).EnsureSuccessStatusCode();
        var done = await (await dana.PostAsJsonAsync($"/api/tasks/{task.Id}/status", new { status = "done" }, Ct)).Content.ReadFromJsonAsync<TaskView>(Ct);
        Assert.Equal("done", done!.Status);
        Assert.NotNull(done.CompletedAt);
        (await dana.PostAsJsonAsync($"/api/tasks/{task.Id}/status", new { status = "open", reason = "Client asked for changes" }, Ct)).EnsureSuccessStatusCode();

        var history = await dana.GetFromJsonAsync<Event[]>($"/api/tasks/{task.Id}/history", Ct);
        Assert.Equal(["created", "updated", "completed", "reopened"], history!.Select(e => e.Kind));
        Assert.Equal(["title", "priority"], history![1].Changed);
        Assert.Equal("Client asked for changes", history[3].Reason);
    }

    private static async Task<TaskView> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TaskView>(Ct))!;
    }

    private async Task<HttpClient> ManagerAsync()
    {
        var client = factory.CreateClient();
        var setup = await client.PostAsJsonAsync("/api/setup", new
        {
            orgName = "Halden Group",
            mode = "organisation",
            displayName = "Dana Levi",
            email = "dana@example.com",
            password = "correct-horse-battery",
            language = "en",
            timeZone = "Europe/Malta",
        }, Ct);
        if (setup.StatusCode == HttpStatusCode.Conflict)
        {
            (await client.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = "correct-horse-battery" }, Ct)).EnsureSuccessStatusCode();
        }

        return client;
    }

    private async Task<HttpClient> MemberAsync(string email)
    {
        await ManagerAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var org = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.FirstAsync(Ct);
            var user = new KeptUser { OrgId = org.Id, UserName = email, Email = email, DisplayName = email, Language = "en", TimeZone = "Europe/Malta" };
            Assert.True((await users.CreateAsync(user, "correct-horse-battery")).Succeeded);
            await users.AddToRoleAsync(user, Roles.Member);
        }

        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = "correct-horse-battery" }, Ct)).EnsureSuccessStatusCode();
        return client;
    }
}
