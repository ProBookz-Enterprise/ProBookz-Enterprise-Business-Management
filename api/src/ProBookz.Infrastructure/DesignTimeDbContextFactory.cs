using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using ProBookz.Application;

namespace ProBookz.Infrastructure;

/// <summary>Used only by `dotnet ef migrations add`. Reads the connection string from PROBOOKZ_DB; no password is kept in the source.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("PROBOOKZ_DB") ?? "Host=localhost;Database=probookz";
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).UseSnakeCaseNamingConvention().Options;
        return new AppDbContext(options, new FixedTenantContext(Guid.Empty));
    }
}
