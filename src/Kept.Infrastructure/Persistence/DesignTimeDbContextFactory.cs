using Kept.Core.Organisations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kept.Infrastructure.Persistence;

/// <summary>Lets <c>dotnet ef migrations add</c> run without a database or the API host.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<KeptDbContext>
{
    public KeptDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<KeptDbContext>()
            .UseNpgsql("Host=localhost;Database=kept_design")
            .UseSnakeCaseNamingConvention()
            .Options;
        return new KeptDbContext(options, new CurrentOrg());
    }
}
