using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.Slack;

/// <summary>Slack: each person's own connection (user token, read-only), as a signal connector run by the leased runner.</summary>
public sealed class SlackServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SlackOptions>(configuration.GetSection(SlackOptions.Section));
        services.AddSingleton<SlackRateGate>();
        services.AddSingleton<SlackPacing>();
        services.AddHttpClient<ISlackClient, SlackHttpClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<ISlackBot, SlackBotClient>(c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<SlackDm>();
        services.AddScoped<ISignalConnector, SlackConnector>();
        services.AddScoped<IConnectionRevoker, SlackRevoker>();
        services.AddSingleton(new SourceDescriptor(SignalProviders.Slack, "Slack", ConnectionScope.User, NeedsConsent: true));
    }
}
