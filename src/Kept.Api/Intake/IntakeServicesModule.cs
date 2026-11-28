using Kept.Api.Platform;
using Kept.Api.Sources;
using Kept.Core.Integrations;
using Kept.Core.Intake;

namespace Kept.Api.Intake;

/// <summary>The signal sink, the intake agent and the built-in sources' descriptors.</summary>
public sealed class IntakeServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IntakeService>();
        services.AddScoped<ISignalSink>(sp => sp.GetRequiredService<IntakeService>());
        services.AddScoped<IntakeAi>();
        services.AddScoped<SignalSync>();
        services.AddScoped<IntakeFeedbackService>();
        services.AddScoped<IncomingQueries>();
        services.AddScoped<IntakeAgent>();

        services.AddSingleton(new SourceDescriptor(Providers.GoogleCalendar, "Google Calendar", ConnectionScope.User));
        services.AddSingleton(new SourceDescriptor(Providers.Gmail, "Gmail", ConnectionScope.User, NeedsConsent: true));
        services.AddSingleton(new SourceDescriptor(Providers.SharedGmail, "Shared inbox", ConnectionScope.Org));
        services.AddSingleton(new SourceDescriptor(Providers.Twenty, "Twenty CRM", ConnectionScope.Org));
        services.AddSingleton(new SourceDescriptor(SignalProviders.Webhook, "Webhooks", ConnectionScope.Org));
    }
}
