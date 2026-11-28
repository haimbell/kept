using Kept.Api.Platform;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Search;

public sealed class SearchServicesModule : IServiceModule
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<SearchIndexInterceptor>();
        // The index stays in sync with every SaveChanges, whichever slice saves.
        services.ConfigureDbContext<KeptDbContext>((sp, options) => options.AddInterceptors(sp.GetRequiredService<SearchIndexInterceptor>()));
        services.AddScoped<SearchService>();
        services.AddScoped<SearchIndexer>();
        services.Configure<SearchOptions>(configuration.GetSection(SearchOptions.Section));
        services.AddSingleton<EmbeddingJob>();
        services.AddHostedService(sp => sp.GetRequiredService<EmbeddingJob>());
    }
}
