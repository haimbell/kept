using Kept.Api.Platform;
using Kept.Core.Integrations;
using Kept.Core.Intake;
using Kept.Api.Sources.ConnectorApps;

namespace Kept.Api.Sources.GitHub;

/// <summary>GitHub: the App (manifest, installations, webhooks), each person's connection, and the polling signal connector.</summary>
public sealed class GitHubServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GitHubOptions>(configuration.GetSection(GitHubOptions.Section));
        services.AddHttpClient<IGitHubClient, GitHubHttpClient>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<GitHubInstallations>();
        services.AddScoped<GitHubWebhookIntake>();
        services.AddScoped<GitHubLinkedWork>();
        services.AddScoped<GitHubClosedWork>();
        services.AddScoped<ISignalConnector, GitHubConnector>();
        services.AddScoped<IConnectionRevoker, GitHubRevoker>();
        services.AddSingleton(GitHubAppAssist.Source);
        services.AddSingleton(new SourceDescriptor(SignalProviders.GitHub, "GitHub", ConnectionScope.User, NeedsConsent: true));
    }
}
