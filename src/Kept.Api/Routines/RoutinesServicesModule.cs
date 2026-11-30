using Kept.Api.Platform;

namespace Kept.Api.Routines;

/// <summary>Routines: the service behind the endpoints, the chatbot tools and the routines job (run by the job runner, see SyncService).</summary>
public sealed class RoutinesServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddScoped<RoutineService>();
}
