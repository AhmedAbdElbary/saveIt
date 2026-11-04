using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Web.Configuration;

internal static class OptimizationLimitsServiceExtensions
{
    public static IServiceCollection AddOptimizationLimits(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var section = provider.GetRequiredService<IConfiguration>().GetSection("OptimizationLimits");
            if (section.Value is not null)
            {
                throw new InvalidOperationException("OptimizationLimits must be a configuration object.");
            }

            foreach (var child in section.GetChildren())
            {
                // Binder may ignore explicit nulls; only omitted properties may retain defaults.
                if (string.IsNullOrWhiteSpace(child.Value) || child.GetChildren().Any())
                {
                    throw new InvalidOperationException($"{child.Path} must be a nonblank scalar value.");
                }
            }

            var options = new OptimizationLimitsOptions();
            section.Bind(options, binding => binding.ErrorOnUnknownConfiguration = true);
            return new ServerLimits(
                new DemandLimits(options.MaximumDemandRows, options.MaximumExpandedPieces),
                options.MaximumCandidateEvaluations, options.MaximumExecutionTime);
        });
        services.AddSingleton(provider => provider.GetRequiredService<ServerLimits>().Demand);
        services.AddHostedService<LimitsStartupValidation>();
        return services;
    }

    private sealed class LimitsStartupValidation(ServerLimits limits) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            // Resolving the singleton at host startup rejects invalid configuration before serving requests.
            _ = limits;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

internal sealed class OptimizationLimitsOptions
{
    /// <summary>Caps rows inspected/retained during validation; larger values increase input work and memory.</summary>
    public int MaximumDemandRows { get; set; } = DemandLimits.DefaultMaximumDemandRows;

    /// <summary>Caps total quantities before expansion; larger values allow larger jobs and potential search cost.</summary>
    public long MaximumExpandedPieces { get; set; } = DemandLimits.DefaultMaximumExpandedPieces;

    /// <summary>Caps requested deterministic search effort, not physical feasibility or optimality.</summary>
    public long MaximumCandidateEvaluations { get; set; } = ServerLimits.DefaultMaximumCandidateEvaluations;

    /// <summary>Caps requested cooperative execution time; does not forcibly terminate an uncooperative solver.</summary>
    public TimeSpan MaximumExecutionTime { get; set; } = ServerLimits.DefaultMaximumExecutionTime;
}
