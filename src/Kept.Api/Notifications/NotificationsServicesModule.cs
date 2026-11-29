using Kept.Api.Platform;

namespace Kept.Api.Notifications;

/// <summary>Web Push: the VAPID keys, the sender, the notify and morning jobs' services (run by the job runner, see SyncService).</summary>
public sealed class NotificationsServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.Section));
        services.AddSingleton<VapidKeyStore>();
        services.AddHttpClient<IPushSender, WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<NotificationService>();
        services.AddScoped<CheckInService>();
        services.AddScoped<PlanEntries>();
        services.AddScoped<MorningService>();
    }
}
