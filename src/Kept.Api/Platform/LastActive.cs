using System.Collections.Concurrent;
using System.Security.Claims;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Platform;

/// <summary>
/// Keeps <see cref="Kept.Infrastructure.Identity.KeptUser.LastActiveAt"/>: at most one write per person every
/// <see cref="Every"/>. This instance remembers when it last wrote, so most requests cost nothing; the update's own
/// condition keeps several instances from writing more often than that.
/// </summary>
public sealed class LastActive(TimeProvider clock)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _written = new();

    public async Task TouchAsync(KeptDbContext db, Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (_written.TryGetValue(userId, out var last) && now - last < Every && now >= last)
        {
            return;
        }

        _written[userId] = now;
        var before = now - Every;
        await db.Users.Where(u => u.Id == userId && (u.LastActiveAt == null || u.LastActiveAt <= before || u.LastActiveAt > now))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastActiveAt, now), ct);
    }
}

/// <summary>
/// Marks the signed-in person active. Runs after authorization, so a bearer token on /mcp counts as well as the web
/// app's cookie. Never fails the request it rides on.
/// </summary>
public sealed class LastActiveMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, LastActive lastActive, KeptDbContext db, ILogger<LastActiveMiddleware> log)
    {
        if (context.User.Identity?.IsAuthenticated == true && Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            try
            {
                await lastActive.TouchAsync(db, userId, context.RequestAborted);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Could not record last active");
            }
        }

        await next(context);
    }
}

public sealed class LastActiveModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddSingleton<LastActive>();
}
