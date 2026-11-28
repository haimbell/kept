using System.Reflection;

namespace Kept.Api.Platform;

public static class ModuleDiscovery
{
    /// <summary>Kept's own assemblies: the API plus any loaded Kept.* assembly (connector projects, for example).</summary>
    private static IEnumerable<Assembly> KeptAssemblies() =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name is { } name && (name == "Kept.Api" || name.StartsWith("Kept.", StringComparison.Ordinal)))
            .Append(typeof(ModuleDiscovery).Assembly)
            .Distinct();

    public static IEnumerable<Type> Implementations<T>() =>
        KeptAssemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(T).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

    public static IServiceCollection AddServiceModules(this IServiceCollection services, IConfiguration configuration)
    {
        foreach (var type in Implementations<IServiceModule>())
        {
            ((IServiceModule)Activator.CreateInstance(type)!).AddServices(services, configuration);
        }

        return services;
    }

    public static IEndpointRouteBuilder MapEndpointModules(this IEndpointRouteBuilder app)
    {
        var modules = Implementations<IEndpointModule>()
            .Select(t => (IEndpointModule)ActivatorUtilities.CreateInstance(app.ServiceProvider, t))
            .OrderBy(m => m.Order)
            .ToList();
        foreach (var module in modules)
        {
            module.Map(app);
        }

        return app;
    }
}
