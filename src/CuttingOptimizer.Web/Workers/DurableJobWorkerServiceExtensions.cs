using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CuttingOptimizer.Web.Workers;

/// <summary>Service registration helpers for the single-replica durable cutting optimization worker.</summary>
public static class DurableJobWorkerServiceExtensions
{
    /// <summary>
    /// Registers <see cref="TimeProvider"/>, <see cref="ICuttingOptimizer"/>, scoped
    /// <see cref="JobAttemptExecutor"/>, scoped <see cref="JobRecoveryCoordinator"/>, and the
    /// hosted <see cref="DurableJobWorker"/>.
    /// </summary>
    public static IServiceCollection AddDurableJobWorker(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICuttingOptimizer>(static sp =>
        {
            return new BoundedLocalSearchOptimizer(timeProvider: sp.GetRequiredService<TimeProvider>());
        });

        services.AddScoped(static sp =>
        {
            return new JobAttemptExecutor(
                sp.GetRequiredService<IJobExecutionLeasePort>(),
                sp.GetRequiredService<IJobFinalizationPort>(),
                sp.GetRequiredService<ICuttingOptimizer>(),
                sp.GetRequiredService<TimeProvider>());
        });

        services.TryAddSingleton<JobRecoveryFailureTracker>();
        services.AddScoped(static sp =>
        {
            return new JobRecoveryCoordinator(
                sp.GetRequiredService<IJobRecoveryPort>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<JobRecoveryFailureTracker>());
        });

        services.AddHostedService<DurableJobWorker>();
        return services;
    }
}
