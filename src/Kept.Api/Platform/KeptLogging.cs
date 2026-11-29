using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;

namespace Kept.Api.Platform;

/// <summary>
/// Serilog, configured from the <c>Serilog</c> section (levels, overrides, extra sinks) like any Serilog app, writing
/// to stdout in the format <c>Logging:Format</c> names: <c>json</c> (default; compact JSON, one event per line) or
/// <c>text</c> (readable, for development). Env: <c>Logging__Format</c>, <c>Serilog__MinimumLevel__Default</c>.
/// </summary>
public static class KeptLogging
{
    public const string FormatKey = "Logging:Format";

    private const string TextTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>Text only when asked for; anything else (unset, a typo) is JSON, which log shippers can parse.</summary>
    public static bool IsText(string? format) => string.Equals(format?.Trim(), "text", StringComparison.OrdinalIgnoreCase);

    public static ITextFormatter Formatter(string? format) =>
        IsText(format) ? new MessageTemplateTextFormatter(TextTemplate) : new RenderedCompactJsonFormatter();

    /// <summary>
    /// Logs what happens before configuration is read (a bad connection string, a failed migration). Reads the
    /// format from the environment, since appsettings aren't loaded yet.
    /// </summary>
    public static Serilog.ILogger Bootstrap()
    {
        var format = Environment.GetEnvironmentVariable("Logging__Format");
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        format ??= environment == "Development" ? "text" : "json";
        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(Formatter(format))
            .CreateLogger();
    }

    /// <summary>
    /// The app's logger. Its own instance, not the static <see cref="Log.Logger"/>, so several hosts in one process
    /// (the tests) don't share or freeze one. Sinks registered in DI as <c>ILogEventSink</c> are added too.
    /// </summary>
    public static IServiceCollection AddKeptLogging(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSerilog((sp, logger) => logger
            .MinimumLevel.Information()
            .ReadFrom.Configuration(configuration)
            .ReadFrom.Services(sp)
            .Enrich.FromLogContext()
            .WriteTo.Console(Formatter(configuration[FormatKey])),
            preserveStaticLogger: true);

    /// <summary>
    /// One event per request: method, path without the query string, status and elapsed time, plus the org and user
    /// <see cref="CurrentOrgMiddleware"/> found. No bodies or headers. Health probes log at Verbose (off by default).
    /// </summary>
    public static IApplicationBuilder UseKeptRequestLogging(this IApplicationBuilder app) =>
        app.UseSerilogRequestLogging(options =>
        {
            // The app's logger; left unset, the middleware writes to the static (bootstrap) one.
            options.Logger = app.ApplicationServices.GetRequiredService<Serilog.ILogger>();
            options.MessageTemplate = "HTTP {RequestMethod:l} {RequestPath:l} responded {StatusCode} in {Elapsed:0.0000} ms";
            options.IncludeQueryInRequestPath = false;
            options.GetLevel = (context, _, error) =>
                error is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error
                : context.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose
                : LogEventLevel.Information;
        });
}
