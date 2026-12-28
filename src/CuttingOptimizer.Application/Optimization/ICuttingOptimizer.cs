using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>
/// Executes deterministic, bounded 1D cutting-stock optimization under validated execution limits
/// and cooperative cancellation.
/// </summary>
public interface ICuttingOptimizer
{
    /// <summary>Stable identifier of the optimization algorithm.</summary>
    string AlgorithmName { get; }

    /// <summary>Semantic version of the optimization algorithm behavior.</summary>
    string AlgorithmVersion { get; }

    /// <summary>
    /// Optimizes <paramref name="problem"/> within <paramref name="effectiveLimits"/> and
    /// observes <paramref name="cancellationToken"/> cooperatively across search checkpoints.
    /// </summary>
    /// <param name="problem">Structurally validated 1D cutting problem.</param>
    /// <param name="effectiveLimits">Validated evaluation and cooperative execution-time budgets.</param>
    /// <param name="cancellationToken">Cooperative cancellation signal.</param>
    /// <returns>Truthful optimization outcome containing any fully validated retained plan and stop metadata.</returns>
    CuttingOptimizationResult Optimize(
        CuttingProblem problem,
        EffectiveExecutionLimits effectiveLimits,
        CancellationToken cancellationToken = default);
}
