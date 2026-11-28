using Kept.Infrastructure;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddKeptInfrastructure(builder.Configuration);
builder.Services.AddHealthChecks().AddDbContextCheck<KeptDbContext>(tags: ["ready"]);

var app = builder.Build();

// `migrate` applies pending migrations and exits; the compose/helm migration job runs this.
if (args.Contains("migrate"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Database.MigrateAsync();
    return;
}

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.UseStaticFiles();
app.MapFallbackToFile("index.html");

app.Run();
