using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Persistence.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace CuttingOptimizer.Persistence;

/// <summary>Service registration helpers for PostgreSQL 18 durable job persistence.</summary>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers a singleton <see cref="NpgsqlDataSource"/>, scoped <see cref="CuttingOptimizerDbContext"/>
    /// targeting PostgreSQL 18, and all scoped PostgreSQL job ports.
    /// </summary>
    public static IServiceCollection AddCuttingOptimizerPersistence(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A non-blank PostgreSQL connection string is required.", nameof(connectionString));
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(_ =>
        {
            return new NpgsqlDataSourceBuilder(connectionString).Build();
        });

        services.AddDbContext<CuttingOptimizerDbContext>((sp, options) =>
        {
            options.UseNpgsql(
                sp.GetRequiredService<NpgsqlDataSource>(),
                static npgsql =>
                {
                    npgsql.SetPostgresVersion(18, 0);
                });
        });

        services.AddScoped<IJobSubmissionPort, PostgreSqlJobSubmissionPort>();
        services.AddScoped<IJobQueryPort, PostgreSqlJobQueryPort>();
        services.AddScoped<IJobExecutionLeasePort, PostgreSqlJobExecutionLeasePort>();
        services.AddScoped<IJobCancellationPort, PostgreSqlJobCancellationPort>();
        services.AddScoped<IJobFinalizationPort, PostgreSqlJobFinalizationPort>();
        services.AddScoped<IJobRecoveryPort, PostgreSqlJobRecoveryPort>();

        return services;
    }
}
