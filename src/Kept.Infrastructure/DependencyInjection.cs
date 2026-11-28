using Kept.Core.Organisations;
using Kept.Core.Scheduling;
using Kept.Core.Security;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Kept.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddKeptInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not set.");

        services.AddScoped<CurrentOrg>();
        services.AddScoped<ICurrentOrg>(sp => sp.GetRequiredService<CurrentOrg>());
        services.AddDbContext<KeptDbContext>(options => options
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention());

        services.AddDataProtection()
            .SetApplicationName("kept")
            .PersistKeysToDbContext<KeptDbContext>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<IScheduler, RuleBasedScheduler>();

        services.AddIdentityCore<KeptUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 10;
                // Length over composition rules (NIST SP 800-63B).
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireDigit = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.Lockout.MaxFailedAccessAttempts = 10;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<KeptDbContext>()
            .AddClaimsPrincipalFactory<KeptClaimsPrincipalFactory>()
            .AddSignInManager();

        return services;
    }
}
