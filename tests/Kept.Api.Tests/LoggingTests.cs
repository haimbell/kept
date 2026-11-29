using System.Collections.Concurrent;
using System.Text.Json;
using Kept.Api.Platform;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;
using Serilog.Parsing;

namespace Kept.Api.Tests;

/// <summary>Collects log events in memory; registered as an extra sink by <see cref="KeptApiFactory"/>.</summary>
public sealed class LogCapture : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyList<LogEvent> Events => [.. _events];

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
}

/// <summary>Structured logging: the stdout format, and one safe line per request.</summary>
public sealed class LoggingTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null)]
    [InlineData("json")]
    [InlineData("JSON")]
    [InlineData("jsno")]
    public void Json_is_the_default_and_anything_but_text(string? format) =>
        Assert.IsType<RenderedCompactJsonFormatter>(KeptLogging.Formatter(format));

    [Theory]
    [InlineData("text")]
    [InlineData(" Text ")]
    public void Text_is_chosen_by_config(string format) =>
        Assert.IsType<MessageTemplateTextFormatter>(KeptLogging.Formatter(format));

    [Fact]
    public void Json_is_one_event_per_line()
    {
        var template = new MessageTemplateParser().Parse("Job {Key} failed");
        var logEvent = new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Warning, new InvalidOperationException("boom\nsecond line"), template,
            [new LogEventProperty("Key", new ScalarValue("sync:1"))]);
        using var output = new StringWriter();

        KeptLogging.Formatter("json").Format(logEvent, output);

        var line = output.ToString().TrimEnd('\n', '\r');
        Assert.DoesNotContain('\n', line);
        using var json = JsonDocument.Parse(line);
        Assert.Equal("Job \"sync:1\" failed", json.RootElement.GetProperty("@m").GetString());
        Assert.Equal("Warning", json.RootElement.GetProperty("@l").GetString());
        Assert.Equal("sync:1", json.RootElement.GetProperty("Key").GetString());
        Assert.Contains("boom", json.RootElement.GetProperty("@x").GetString());
    }

    [Fact]
    public async Task A_request_logs_its_path_status_org_and_user_but_never_the_query_string()
    {
        var client = await factory.ManagerAsync();

        (await client.GetAsync("/api/me?access_token=s3cret-token", Ct)).EnsureSuccessStatusCode();
        await client.GetAsync("/health/live?probe=s3cret-token", Ct);

        var requests = factory.Logs.Events.Where(e => e.Properties.TryGetValue("SourceContext", out var source)
            && source is ScalarValue { Value: "Serilog.AspNetCore.RequestLoggingMiddleware" }).ToList();
        var me = Assert.Single(requests, e => Path(e) == "/api/me");
        Assert.Equal(LogEventLevel.Information, me.Level);
        Assert.Equal("GET", ((ScalarValue)me.Properties["RequestMethod"]).Value);
        Assert.Equal(200, ((ScalarValue)me.Properties["StatusCode"]).Value);
        Assert.True(me.Properties.ContainsKey("Elapsed"));
        Assert.True(me.Properties.ContainsKey("OrgId"));
        Assert.True(me.Properties.ContainsKey("UserId"));
        // Health probes log at Verbose, below the default level.
        Assert.DoesNotContain(requests, e => Path(e)?.StartsWith("/health") == true);
        Assert.DoesNotContain(factory.Logs.Events, e => e.RenderMessage().Contains("s3cret") || e.Properties.Values.Any(v => v.ToString().Contains("s3cret")));
    }

    private static string? Path(LogEvent e) => e.Properties.TryGetValue("RequestPath", out var path) ? (path as ScalarValue)?.Value as string : null;
}
