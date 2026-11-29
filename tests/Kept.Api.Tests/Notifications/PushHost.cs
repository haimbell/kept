using System.Collections.Concurrent;
using System.Net.Http.Json;
using Kept.Api.Notifications;
using Kept.Core.Notifications;
using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Notifications;

/// <summary>A push service stand-in: records what each endpoint was sent and answers what a test asks for.</summary>
public sealed class FakePushSender : IPushSender
{
    public ConcurrentQueue<(string Endpoint, PushPayload Payload, bool Urgent)> Sent { get; } = new();

    /// <summary>Endpoints that answer 410 Gone or fail.</summary>
    public ConcurrentDictionary<string, PushResult> Answers { get; } = new();

    public Task<PushResult> SendAsync(PushDevice device, PushPayload payload, bool urgent, CancellationToken ct)
    {
        var answer = Answers.GetValueOrDefault(device.Endpoint, PushResult.Delivered);
        if (answer == PushResult.Delivered)
        {
            Sent.Enqueue((device.Endpoint, payload, urgent));
        }

        return Task.FromResult(answer);
    }

    public List<PushPayload> To(string endpoint) => [.. Sent.Where(s => s.Endpoint == endpoint).Select(s => s.Payload)];
}

/// <summary>The API with the fake push sender and a short burst window, over the class's database.</summary>
internal sealed class PushHost
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PushHost(KeptApiFactory factory)
    {
        Base = factory;
        App = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Push:DebounceSeconds", "20");
            b.UseSetting("Push:MaxWaitSeconds", "120");
            b.ConfigureTestServices(s => s.AddSingleton<IPushSender>(Push));
        });
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakePushSender Push { get; } = new();

    public static PushHost For(KeptApiFactory factory) => new(factory);

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = App.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    public async Task<(HttpClient Client, Guid Id)> MemberAsync(string email)
    {
        var (_, id) = await Base.MemberAsync(email);
        return (await LoginAsync(email), id);
    }

    /// <summary>Subscribes a browser for the person; returns its endpoint.</summary>
    public static async Task<string> DeviceAsync(HttpClient client, string name)
    {
        var endpoint = $"https://push.example.com/send/{name}-{Guid.NewGuid():N}";
        (await client.PostAsJsonAsync("/api/notifications/devices", new { endpoint, p256dh = "BPk-key", auth = "auth-secret", label = "Chrome on macOS" }, Ct)).EnsureSuccessStatusCode();
        return endpoint;
    }

    public async Task AsOrgAsync(Func<IServiceProvider, KeptDbContext, Task> work)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(orgId))
        {
            await work(scope.ServiceProvider, db);
            await db.SaveChangesAsync(Ct);
        }
    }

    /// <summary>One pass of the org's notify job, as the runner would run it.</summary>
    public Task TickAsync() => AsOrgAsync((sp, _) => sp.GetRequiredService<NotificationService>().TickAsync(Ct));
}
