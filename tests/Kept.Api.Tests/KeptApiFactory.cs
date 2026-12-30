using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Testcontainers.PostgreSql;

namespace Kept.Api.Tests;

/// <summary>The real API against a throwaway Postgres (same image as compose), migrated once per test class.</summary>
public sealed class KeptApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Database.MigrateAsync();
    }

    /// <summary>The app's clock. Real time unless a test sets it.</summary>
    public TestClock Clock { get; } = new();

    /// <summary>Every AI call in tests goes here; nothing reaches a real provider.</summary>
    public FakeAiClient Ai { get; } = new();

    /// <summary>Every email the app sends; nothing reaches a real server. Set up by default, as with SMTP configured.</summary>
    public FakeEmailSender Email { get; } = new();

    /// <summary>Public holiday lists, instead of date.nager.at.</summary>
    public FakeHolidaySource Holidays { get; } = new();

    /// <summary>Every event the app logs, as the configured sinks get it.</summary>
    public LogCapture Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Postgres", _postgres.GetConnectionString());
        builder.UseSetting("Kept:Search:EmbedIntervalSeconds", "0");
        // Background sync and policy ticks run only when a test calls them.
        builder.UseSetting("Sources:RunnerEnabled", "false");
        builder.UseSetting("Kept:Holidays:IntervalHours", "0");
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<Kept.Api.Ai.IAiClient>(Ai);
            services.AddSingleton<Kept.Api.Email.IEmailSender>(Email);
            services.AddSingleton<ILogEventSink>(Logs);
            services.AddSingleton<Kept.Api.Holidays.IHolidaySource>(Holidays);
            // The test client drops expired cookies by the real clock, while the app stamps them by the test's: a session
            // cookie has no expiry to compare. The sign-in itself still expires by the app's clock.
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, o =>
            {
                var signingIn = o.Events.OnSigningIn;
                o.Events.OnSigningIn = context =>
                {
                    context.Properties.IsPersistent = false;
                    return signingIn(context);
                };
            });
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}

/// <summary>A clock tests can stop at a chosen instant.</summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset? _now;

    public void Set(DateTimeOffset now) => _now = now;

    public override DateTimeOffset GetUtcNow() => _now ?? base.GetUtcNow();
}

/// <summary>Keeps the emails the app sends. <see cref="Enabled"/> off plays an install without SMTP; <see cref="Fail"/> a server that refuses.</summary>
public sealed class FakeEmailSender : Kept.Api.Email.IEmailSender
{
    public System.Collections.Concurrent.ConcurrentQueue<Kept.Api.Email.EmailMessage> Sent { get; } = new();

    public bool Enabled { get; set; } = true;

    public bool Fail { get; set; }

    public Kept.Api.Email.EmailMessage To(string email) => Sent.Last(m => m.To == email);

    public Task SendAsync(Kept.Api.Email.EmailMessage message, CancellationToken ct)
    {
        if (Fail)
        {
            throw new InvalidOperationException("The fake SMTP server refused it.");
        }

        Sent.Enqueue(message);
        return Task.CompletedTask;
    }
}

public sealed class FakeHolidaySource : Kept.Api.Holidays.IHolidaySource
{
    public Dictionary<(string Country, int Year), List<Kept.Api.Holidays.HolidayEntry>> Lists { get; } = new();

    public bool Down { get; set; }

    public int Calls { get; private set; }

    public Task<IReadOnlyList<Kept.Api.Holidays.HolidayEntry>> HolidaysAsync(string country, int year, CancellationToken ct)
    {
        Calls++;
        if (Down) throw new HttpRequestException("down");
        return Task.FromResult<IReadOnlyList<Kept.Api.Holidays.HolidayEntry>>(Lists.GetValueOrDefault((country, year)) ?? []);
    }

    public Task<IReadOnlyList<Kept.Api.Holidays.HolidayCountry>> CountriesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Kept.Api.Holidays.HolidayCountry>>([new("MT", "Malta"), new("PH", "Philippines"), new("UA", "Ukraine"), new("US", "United States")]);
}
