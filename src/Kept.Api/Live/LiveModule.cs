using System.Security.Claims;
using System.Text.Json;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kept.Api.Live;

public sealed class LiveServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<LiveHub>();
        // Its own small pool: one connection that LISTENs for as long as the app runs, and short ones to NOTIFY.
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(configuration.GetConnectionString("Postgres")) { Name = "kept-live" }.Build());
        services.AddSingleton<PostgresLiveBus>(sp => new(sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<LiveHub>(), sp.GetRequiredService<ILogger<PostgresLiveBus>>()));
        services.AddSingleton<ILiveNotifier>(sp => sp.GetRequiredService<PostgresLiveBus>());
        services.AddHostedService(sp => sp.GetRequiredService<PostgresLiveBus>());
        services.AddSingleton<LiveInterceptor>();
        // Every SaveChanges, whichever slice saves, tells the open pages once it is committed.
        services.ConfigureDbContext<KeptDbContext>((sp, options) => options.AddInterceptors(sp.GetRequiredService<LiveInterceptor>()));
    }
}

/// <summary>
/// GET /api/live: a server-sent event stream of what changed in the signed-in person's org, for the web app to reload
/// what it shows (web/src/lib/live.ts). Each event is { topics, users } (users null: anyone); nothing about the change
/// itself, so a page still asks the API with the person's own access. A comment line every 25 seconds keeps proxies from
/// closing a quiet stream. On reconnect the page reloads everything it follows, so nothing missed in between stays missed.
/// </summary>
public sealed class LiveModule : IEndpointModule
{
    public const string Path = "/api/live";

    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(25);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, ClaimsPrincipal principal, UserManager<KeptUser> users, KeptDbContext db, LiveHub hub,
            IHostApplicationLifetime lifetime) =>
        {
            var me = await Actor.LoadAsync(principal, users, db);
            // The stream lives for hours: don't hold the request's database connection meanwhile.
            await db.Database.CloseConnectionAsync();
            using var subscription = hub.Subscribe(me.OrgId);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
            var ct = stop.Token;

            var response = http.Response;
            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-cache, no-transform";
            // nginx (and ingress-nginx) would otherwise hold the events back in its buffer.
            response.Headers["X-Accel-Buffering"] = "no";
            await response.WriteAsync("retry: 3000\n: connected\n\n", ct);
            await response.Body.FlushAsync(ct);

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var beat = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    beat.CancelAfter(Heartbeat);
                    string line;
                    try
                    {
                        var change = await subscription.Reader.ReadAsync(beat.Token);
                        line = $"data: {JsonSerializer.Serialize(new { topics = change.Topics, users = change.Users }, Json)}\n\n";
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        line = ": ping\n\n";
                    }

                    await response.WriteAsync(line, ct);
                    await response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                // The page closed, or the app is stopping: the browser reconnects (to another instance, if need be).
            }
        }).RequireAuthorization();
}
