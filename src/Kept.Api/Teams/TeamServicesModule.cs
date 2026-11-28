using Kept.Api.Platform;

namespace Kept.Api.Teams;

public sealed class TeamServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddScoped<TeamLoadService>();
}
