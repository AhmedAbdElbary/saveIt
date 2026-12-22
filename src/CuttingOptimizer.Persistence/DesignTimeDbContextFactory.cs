using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CuttingOptimizer.Persistence;

/// <summary>Self-contained design-time factory for generating and inspecting the single PostgreSQL 18 migration stream.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CuttingOptimizerDbContext>
{
    private const string ConnectionStringEnvVar = "CO_MIGRATION_CONNECTION";
    private const string DesignTimePlaceholderConnectionString =
        "Host=127.0.0.1;Port=5432;Database=cutting_optimizer_design;Username=design_time;Password=design_time";

    public CuttingOptimizerDbContext CreateDbContext(string[] args)
    {
        var configured = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);
        var connectionString = string.IsNullOrWhiteSpace(configured)
            ? DesignTimePlaceholderConnectionString
            : configured;

        var optionsBuilder = new DbContextOptionsBuilder<CuttingOptimizerDbContext>();
        optionsBuilder.UseNpgsql(
            connectionString,
            static npgsql =>
            {
                npgsql.SetPostgresVersion(18, 0);
            });

        return new CuttingOptimizerDbContext(optionsBuilder.Options);
    }
}
