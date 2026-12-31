using Kept.Api.Platform;

namespace Kept.Api.Planning;

public sealed class PlanningServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<PlanningService>();
        services.AddScoped<PlanViewBuilder>();
        services.AddScoped<PlanChangeService>();
        services.AddScoped<Attention.FrameMissService>();
    }
}
