using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Execution;

/// <summary>Validated immutable trusted-server ceilings; configuration binding belongs to the host.</summary>
public sealed class ServerLimits
{
    public const long DefaultMaximumCandidateEvaluations = 1_000_000;
    public static TimeSpan DefaultMaximumExecutionTime { get; } = TimeSpan.FromSeconds(10);
    public static ServerLimits Default { get; } = new(DemandLimits.Default);

    public ServerLimits(
        DemandLimits demand,
        long maximumCandidateEvaluations = DefaultMaximumCandidateEvaluations,
        TimeSpan? maximumExecutionTime = null)
    {
        ArgumentNullException.ThrowIfNull(demand);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCandidateEvaluations);
        var time = maximumExecutionTime ?? DefaultMaximumExecutionTime;
        if (time <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumExecutionTime), "Execution time must be positive.");
        }

        Demand = demand;
        MaximumCandidateEvaluations = maximumCandidateEvaluations;
        MaximumExecutionTime = time;
    }

    /// <summary>Limits accepted demand size before expansion; does not change dimensional or kerf rules.</summary>
    public DemandLimits Demand { get; }

    /// <summary>Caps requested search work. More evaluations permit more exploration, not proof of optimality.</summary>
    public long MaximumCandidateEvaluations { get; }

    /// <summary>Caps requested cooperative search duration, not a hard kill or a throughput guarantee.</summary>
    public TimeSpan MaximumExecutionTime { get; }
}
