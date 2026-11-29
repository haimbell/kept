using Kept.Api.Platform;
using Kept.Api.Sources.Confluence;
using Kept.Api.Sources.GitHub;
using Kept.Api.Sources.Slack;
using Microsoft.Extensions.Options;

namespace Kept.Api.Sources.ConnectorApps;

/// <summary>
/// <c>IOptions&lt;SlackOptions&gt;</c> (and Google's, Atlassian's) as the connectors see them: the configured options
/// with the app credentials replaced by <see cref="ConnectorAppStore"/>'s, for the org in scope when they are read.
/// Scoped, and read on every access, so the OAuth start, the callback (after it switches to the state's org) and a
/// sync all use the app the admin saved, without a restart and without touching the connectors.
/// </summary>
internal sealed class ResolvedAppOptions<T>(IOptionsMonitor<T> configured, ConnectorAppStore store, string key, Func<T, ResolvedApp, T> merge) : IOptions<T>
    where T : class
{
    public T Value => merge(configured.CurrentValue, store.Get(key));
}

/// <summary>Registers the store, the admin endpoints' services and the resolved options for the four apps.</summary>
public sealed class ConnectorAppsServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ConnectorAppStore>();
        foreach (var assist in ConnectorAppAssists.BuiltIn) services.AddSingleton(assist);
        // A closed registration wins over the open-generic singleton IOptions<> whatever the module order.
        services.AddScoped<IOptions<SlackOptions>>(sp => new ResolvedAppOptions<SlackOptions>(sp.GetRequiredService<IOptionsMonitor<SlackOptions>>(),
            sp.GetRequiredService<ConnectorAppStore>(), ConnectorAppDefinition.Slack.Key, (o, app) => new SlackOptions
            {
                ClientId = app.ClientId.Value,
                ClientSecret = app.ClientSecret.Value,
                SigningSecret = app.SigningSecret.Value,
                BotToken = app.BotToken.Value,
                PublicUrl = app.PublicUrl.Value,
                RedirectUri = o.RedirectUri,
                MaxWaitSeconds = o.MaxWaitSeconds,
                LookbackDays = o.LookbackDays,
            }));
        services.AddScoped<IOptions<GoogleOptions>>(sp => new ResolvedAppOptions<GoogleOptions>(sp.GetRequiredService<IOptionsMonitor<GoogleOptions>>(),
            sp.GetRequiredService<ConnectorAppStore>(), ConnectorAppDefinition.Google.Key, (o, app) => new GoogleOptions
            {
                ClientId = app.ClientId.Value,
                ClientSecret = app.ClientSecret.Value,
                RedirectUri = o.RedirectUri,
            }));
        services.AddScoped<IOptions<AtlassianOptions>>(sp => new ResolvedAppOptions<AtlassianOptions>(sp.GetRequiredService<IOptionsMonitor<AtlassianOptions>>(),
            sp.GetRequiredService<ConnectorAppStore>(), ConnectorAppDefinition.Atlassian.Key, (o, app) => new AtlassianOptions
            {
                ClientId = app.ClientId.Value,
                ClientSecret = app.ClientSecret.Value,
                RedirectUri = o.RedirectUri,
                MaxRetryWaitSeconds = o.MaxRetryWaitSeconds,
            }));
        services.AddScoped<IOptions<GitHubOptions>>(sp => new ResolvedAppOptions<GitHubOptions>(sp.GetRequiredService<IOptionsMonitor<GitHubOptions>>(),
            sp.GetRequiredService<ConnectorAppStore>(), ConnectorAppDefinition.GitHub.Key, (o, app) => new GitHubOptions
            {
                AppId = app.AppId.Value,
                Slug = app.Slug.Value,
                ClientId = app.ClientId.Value,
                ClientSecret = app.ClientSecret.Value,
                WebhookSecret = app.SigningSecret.Value,
                PrivateKey = app.PrivateKey.Value,
                PublicUrl = o.PublicUrl,
                RedirectUri = o.RedirectUri,
                MaxSearchPages = o.MaxSearchPages,
            }));
    }
}
