using System.Text.Json;
using System.Text.Json.Serialization;
using Kept.Api.Auth;
using Kept.Api.Demo;
using Kept.Api.Platform;
using Kept.Infrastructure;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;

// `healthcheck` probes the running app from inside its container (the runtime image has no curl).
if (args.Contains("healthcheck"))
{
    var port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(';')[0];
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try { return (await http.GetAsync($"http://localhost:{port}/health/live")).IsSuccessStatusCode ? 0 : 1; }
    catch (HttpRequestException) { return 1; }
    catch (TaskCanceledException) { return 1; }
}

// Until the host's logger exists, startup failures still reach stdout in the configured format.
Log.Logger = KeptLogging.Bootstrap();
try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddKeptLogging(builder.Configuration);

    builder.Services.AddKeptInfrastructure(builder.Configuration);
    builder.Services.AddHealthChecks().AddDbContextCheck<KeptDbContext>(tags: ["ready"]);
    builder.Services.AddProblemDetails();

    var oidc = builder.Configuration.GetSection(OidcOptions.Section).Get<OidcOptions>() ?? new OidcOptions();
    builder.Services.Configure<OidcOptions>(builder.Configuration.GetSection(OidcOptions.Section));
    builder.Services.AddScoped<OidcAccounts>();
    var authentication = builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme);
    authentication.AddIdentityCookies();
    authentication.AddKeptOidc(oidc);
    builder.Services.ConfigureApplicationCookie(options =>
    {
        options.Cookie.Name = "kept.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
        // An API answers 401/403; the web app decides where to go.
        options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    });
    builder.Services.AddAuthorization();
    // The system clock; Demo:Now pins it to the demo week for repeatable screenshots (Demo/DemoClock.cs).
    builder.Services.AddSingleton(DemoClock.From(builder.Configuration));
    // Enums travel as camelCase strings ("thisWeek", "deadlineBound").
    builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
    // Each feature registers its own services in an IServiceModule (see Platform/IEndpointModule.cs).
    builder.Services.AddServiceModules(builder.Configuration);

    var app = builder.Build();

    // `migrate` applies pending migrations and exits; the compose/helm migration job runs this.
    if (args.Contains("migrate"))
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Database.MigrateAsync();
        app.Logger.LogInformation("Migrations applied");
        return 0;
    }

    // `seed-demo` fills an empty install with a realistic sample org for dogfooding. Opt-in only, never automatic.
    if (args.Contains("seed-demo"))
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await DemoSeed.RunAsync(scope.ServiceProvider, Console.Out);
    }

    // Behind a TLS-terminating proxy, set ASPNETCORE_FORWARDEDHEADERS_ENABLED=true so redirect URIs use https.
    app.UseExceptionHandler();
    app.UseStaticFiles(new StaticFileOptions
    {
        // The service worker and the manifest are checked on every visit, so a new build reaches installed apps at once.
        // sw.js sits at the root, so its default scope is the whole app.
        OnPrepareResponse = context =>
        {
            if (context.File.Name is "sw.js" or "manifest.webmanifest")
            {
                context.Context.Response.Headers.CacheControl = "no-cache";
            }
        },
    });
    // After static files, so assets don't each get a line.
    app.UseKeptRequestLogging();
    app.UseAuthentication();
    app.UseMiddleware<CurrentOrgMiddleware>();
    app.UseMiddleware<PasswordChangeGate>();
    app.UseAuthorization();
    app.UseMiddleware<LastActiveMiddleware>();

    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
    app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
    // Every IEndpointModule in the Kept assemblies; add a module file instead of editing this list.
    app.MapEndpointModules();
    app.Map("/api/{**rest}", () => Results.NotFound());
    app.MapFallbackToFile("index.html");

    app.Run();
    return 0;
}
// The test host stops Program once the app is built; that isn't a failure.
catch (Exception e) when (e is not HostAbortedException)
{
    Log.Fatal(e, "Kept stopped unexpectedly");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

public partial class Program;
