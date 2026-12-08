using Kept.Api.Platform;
using Kept.Api.Sources.Google;
using Kept.Api.Sources.Policies;
using Kept.Api.Sources.Sync;
using Kept.Api.Sources.Twenty;

namespace Kept.Api.Sources;

/// <summary>Connectors, the sync runner and response-policy services.</summary>
public sealed class SourcesServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GoogleOptions>(configuration.GetSection(GoogleOptions.Section));
        services.Configure<SourcesOptions>(configuration.GetSection(SourcesOptions.Section));

        services.AddHttpClient<IGoogleClient, GoogleHttpClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<ITwentyClient, TwentyHttpClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<GoogleCalendarConnector>();
        services.AddScoped<GmailConnector>();
        services.AddScoped<TwentyConnector>();
        services.AddScoped<TwentyTasks>();
        services.Configure<TwentyWebhookOptions>(configuration.GetSection(TwentyWebhookOptions.Section));
        services.AddScoped<IConnectionRevoker, TwentyWebhookRevoker>();

        services.AddScoped<ClientResolver>();
        services.AddScoped<PolicyPeople>();
        services.AddScoped<TriggerService>();
        services.AddScoped<EscalationService>();
        services.AddScoped<CalendarSync>();
        services.AddScoped<MailboxSync>();
        services.AddScoped<CrmSync>();
        services.AddScoped<JobLeases>();
        services.AddSingleton<SyncService>();
        services.AddHostedService<SyncRunner>();
    }
}
