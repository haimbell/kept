using Kept.Api.Platform;

namespace Kept.Api.Holidays;

/// <summary>Public holidays per country: the source, the service and the job that keeps them current.</summary>
public sealed class HolidaysServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<HolidayOptions>(configuration.GetSection(HolidayOptions.Section));
        services.AddHttpClient<NagerHolidaySource>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient<HebcalHolidaySource>(c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<IHolidaySource, RoutedHolidaySource>();
        services.AddSingleton<HolidayMemo>();
        services.AddScoped<HolidayService>();
        services.AddSingleton<HolidayJob>();
        services.AddHostedService(sp => sp.GetRequiredService<HolidayJob>());
    }
}
