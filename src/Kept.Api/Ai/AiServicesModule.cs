using Kept.Api.Platform;

namespace Kept.Api.Ai;

public sealed class AiServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient("ai", c => c.Timeout = TimeSpan.FromSeconds(90));
        // The seam: tests replace IAiClient with a fake. Everything else goes through AiGateway, which meters.
        services.AddSingleton<IAiClient, AiClient>();
        services.AddScoped<AiGateway>();
        services.AddScoped<AiFeaturesService>();
    }
}
