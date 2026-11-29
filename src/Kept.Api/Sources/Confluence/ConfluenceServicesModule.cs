using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Sources.Confluence;

/// <summary>Confluence Cloud: the Atlassian client, the signal connector and its Sources entry.</summary>
public sealed class ConfluenceServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AtlassianOptions>(configuration.GetSection(AtlassianOptions.Section));
        services.AddHttpClient<IConfluenceClient, ConfluenceHttpClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<ISignalConnector, ConfluenceConnector>();
        services.AddSingleton(new SourceDescriptor(SignalProviders.Confluence, "Confluence", ConnectionScope.User, NeedsConsent: true));
    }
}
