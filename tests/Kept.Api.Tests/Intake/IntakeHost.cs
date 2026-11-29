using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Sources;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Core.Organisations;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests.Intake;

/// <summary>A chat tool in memory, plugged in the way a real connector is: an ISignalConnector for its provider.</summary>
internal sealed class FakeChatConnector : ISignalConnector
{
    public const string Name = "fake-chat";

    public string Provider => Name;

    public ConcurrentQueue<Signal> Pending { get; } = new();
    public ConcurrentQueue<SignalPull> Pulls { get; } = new();

    public Task<IReadOnlyList<Signal>> PullAsync(SignalPull pull, CancellationToken ct)
    {
        Pulls.Enqueue(pull);
        var batch = new List<Signal>();
        while (Pending.TryDequeue(out var s)) batch.Add(s);
        pull.Session.Cursor = $"cursor-{Pulls.Count}";
        return Task.FromResult<IReadOnlyList<Signal>>(batch);
    }
}

/// <summary>The API with the fake chat connector registered, over the class's database and fake AI.</summary>
internal sealed class IntakeHost
{
    private IntakeHost(KeptApiFactory factory)
    {
        Base = factory;
        App = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<ISignalConnector>(Chat);
            s.AddSingleton(new SourceDescriptor(FakeChatConnector.Name, "Fake chat", ConnectionScope.User, NeedsConsent: true));
        }));
    }

    public KeptApiFactory Base { get; }
    public WebApplicationFactory<Program> App { get; }
    public FakeChatConnector Chat { get; } = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IntakeHost For(KeptApiFactory factory) => new(factory);

    public async Task<HttpClient> LoginAsync(string email)
    {
        var client = App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    public async Task<(HttpClient Client, Guid Id)> MemberAsync(string email)
    {
        var (_, id) = await Base.MemberAsync(email);
        return (await LoginAsync(email), id);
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

    public Task AsOrgAsync(Func<IServiceProvider, KeptDbContext, Task> work) => AsOrgAsync<int>(async (sp, db) => { await work(sp, db); return 0; });

    /// <summary>Hands a signal to the sink as a connector's sync would.</summary>
    public Task<SignalReceipt> EmitAsync(Signal signal) =>
        AsOrgAsync((sp, _) => sp.GetRequiredService<ISignalSink>().UpsertAsync(signal, Ct));

    /// <summary>The person's own fake-chat connection, as its OAuth callback would store it, with its sync job due.</summary>
    public Task<Guid> ConnectChatAsync(Guid userId) => AsOrgAsync(async (sp, db) =>
    {
        var connection = new Connection
        {
            Provider = FakeChatConnector.Name,
            Scope = ConnectionScope.User,
            UserId = userId,
            ConnectedById = userId,
            DisplayName = "chat:" + userId,
            CredentialsCiphertext = sp.GetRequiredService<ISecretProtector>().Protect("""{"token":"chat-token"}"""),
        };
        db.Connections.Add(connection);
        await ConnectionsModule.Schedule(db, connection.Id, DateTimeOffset.UtcNow, Ct);
        return connection.Id;
    });

    public static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
}
