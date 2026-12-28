using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Web.Configuration;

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
