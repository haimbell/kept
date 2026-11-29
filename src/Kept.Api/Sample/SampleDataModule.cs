using System.Security.Claims;
using Kept.Api.Platform;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Kept.Api.Sample;

/// <summary>
/// <c>/api/sample-data</c>: "Try with sample data" for the signed-in person. Anyone can turn it on for themselves
/// (their own sample Calendar, Gmail, Slack and GitHub; the sample CRM is shared by the org) and remove it again.
/// <c>?provider=</c> removes one sample source, e.g. after connecting the real one.
/// </summary>
public sealed class SampleDataModule : IEndpointModule, IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<SampleSync>();
        services.AddScoped<SampleDataService>();
    }

    public void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/sample-data").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, SampleDataService samples, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return Results.Ok(await samples.StatusAsync(me.Id, ct));
        });

        group.MapPost("/", async (ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, SampleDataService samples, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            await samples.StartAsync(me.Id, ct);
            return Results.Ok(await samples.StatusAsync(me.Id, ct));
        });

        group.MapGet("/preview", async (string? provider, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, SampleDataService samples, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return Results.Ok(await samples.PreviewAsync(me.Id, Blank(provider), me.IsAdmin, ct));
        });

        group.MapDelete("/", async (string? provider, ClaimsPrincipal p, UserManager<KeptUser> users, KeptDbContext db, SampleDataService samples, CancellationToken ct) =>
        {
            var me = await Actor.LoadAsync(p, users, db);
            return Results.Ok(await samples.RemoveAsync(me.Id, Blank(provider), me.IsAdmin, ct));
        });
    }

    private static string? Blank(string? provider) => string.IsNullOrWhiteSpace(provider) ? null : provider.Trim();
}
