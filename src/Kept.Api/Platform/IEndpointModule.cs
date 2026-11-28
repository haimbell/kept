namespace Kept.Api.Platform;

/// <summary>
/// A feature's HTTP endpoints. Every non-abstract implementation in the Kept assemblies is found by reflection
/// and mapped at startup, so a slice adds a file instead of editing Program.cs. Keep one module per file.
/// </summary>
public interface IEndpointModule
{
    /// <summary>Lower runs first. Only matters for overlapping routes; leave it at 0.</summary>
    int Order => 0;

    void Map(IEndpointRouteBuilder app);
}

/// <summary>A feature's DI registrations (options, services, hosted jobs), discovered like <see cref="IEndpointModule"/>.
/// Needs a public parameterless constructor.</summary>
public interface IServiceModule
{
    void AddServices(IServiceCollection services, IConfiguration configuration);
}
