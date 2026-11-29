using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kept.Api.Notifications;
using Kept.Api.Sources.Slack;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Notifications;

/// <summary>The Kept bot's side of Slack in memory: what it posted and updated, per DM. No test ever calls Slack.</summary>
public sealed class FakeSlackBot : ISlackBot
{
    public const string Token = "xoxb-test-bot";

    public sealed record Message(string Channel, string Ts, string Text, JsonArray Blocks);

    public ConcurrentQueue<Message> Posted { get; } = new();
    public ConcurrentQueue<Message> Updated { get; } = new();

    private int _ts;

    public Task<string> TeamOfAsync(string botToken, CancellationToken ct) =>
        botToken == Token ? Task.FromResult("T0HALDEN") : throw new SlackAuthException("invalid_auth");

    public Task<string> OpenDmAsync(string botToken, string slackUserId, CancellationToken ct) => Task.FromResult("D-" + slackUserId);

    public Task<string> PostAsync(string botToken, string channel, string text, JsonArray blocks, CancellationToken ct)
    {
        var ts = $"1700000000.{Interlocked.Increment(ref _ts):000000}";
        Posted.Enqueue(new Message(channel, ts, text, (JsonArray)blocks.DeepClone()));
        return Task.FromResult(ts);
    }

    public Task UpdateAsync(string botToken, string channel, string ts, string text, JsonArray blocks, CancellationToken ct)
    {
        Updated.Enqueue(new Message(channel, ts, text, (JsonArray)blocks.DeepClone()));
        return Task.CompletedTask;
    }

    public List<Message> To(string slackUser) => [.. Posted.Where(m => m.Channel == "D-" + slackUser)];
}

/// <summary>The API with fake push and a fake Kept bot, Slack's app set up with a signing secret and bot on a public address.</summary>
internal sealed class CheckInHost
{
    public const string SigningSecret = "test-signing-secret";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CheckInHost(KeptApiFactory factory, bool bot)
    {
        Base = factory;
        App = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Push:DebounceSeconds", "20");
            b.UseSetting("Push:MaxWaitSeconds", "120");
            b.UseSetting("Slack:ClientId", "slack-client");
            b.UseSetting("Slack:ClientSecret", "slack-secret");
            b.UseSetting("Slack:SigningSecret", SigningSecret);
            b.UseSetting("Slack:PublicUrl", "https://kept.example.com");
            if (bot)
            {
                b.UseSetting("Slack:BotToken", FakeSlackBot.Token);
            }

            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IPushSender>(Push);
                s.AddSingleton<ISlackBot>(Bot);
            });
        });
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakePushSender Push { get; } = new();
    public FakeSlackBot Bot { get; } = new();

    public static CheckInHost For(KeptApiFactory factory, bool bot = true) => new(factory, bot);

    public HttpClient Anonymous() => App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = Anonymous();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>A member who set their week, zone and language the way the app does, 09:00–17:00 on <paramref name="days"/>.</summary>
    public async Task<(HttpClient Client, Guid Id)> PersonAsync(string email, string zone, DayOfWeek[] days, string language = "en")
    {
        var (_, id) = await Base.MemberAsync(email);
        var client = await LoginAsync(email);
        var week = new { days = days.Select(d => d.ToString().ToLowerInvariant()), start = "09:00", end = "17:00", timeZone = zone, language, recurring = Array.Empty<object>() };
        (await client.PutAsJsonAsync("/api/setup/week", week, Ct)).EnsureSuccessStatusCode();
        return (client, id);
    }

    public async Task<T> AsOrgAsync<T>(Func<IServiceProvider, KeptDbContext, Task<T>> work)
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

    public Task AsOrgAsync(Func<IServiceProvider, KeptDbContext, Task> work) => AsOrgAsync<bool>(async (sp, db) =>
    {
        await work(sp, db);
        return true;
    });

    /// <summary>One pass of the org's notify job, as the runner would run it.</summary>
    public Task TickAsync() => AsOrgAsync((sp, _) => sp.GetRequiredService<NotificationService>().TickAsync(Ct));
}
