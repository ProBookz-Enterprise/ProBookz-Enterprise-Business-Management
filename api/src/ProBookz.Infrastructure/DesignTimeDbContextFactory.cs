using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using ProBookz.Application;

namespace ProBookz.Infrastructure;

/// <summary>Used only by `dotnet ef migrations add`. Reads PROBOOKZ_DB or falls back to a local database.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("PROBOOKZ_DB") ?? "Host=localhost;Database=probookz;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).UseSnakeCaseNamingConvention().Options;
        return new AppDbContext(options, new FixedTenantContext(Guid.Empty));
    }
}
