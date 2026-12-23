using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Persistence.Entities;

/// <summary>Immutable versioned committed cutting plan row persisted atomically with terminal finalization.</summary>
public sealed class JobResultEntity
{
    public Guid JobId { get; set; }

    public int SchemaVersion { get; set; }

    public JobStatus CommittedStatus { get; set; }

    public JobTerminationReason CommittedTerminationReason { get; set; }

    public SolverTerminationReason? RawSolverTerminationReason { get; set; }

    public string AlgorithmName { get; set; } = string.Empty;

    public string AlgorithmVersion { get; set; } = string.Empty;

    public bool OptimalityProven { get; set; }

    public string EffectiveLimitsJson { get; set; } = string.Empty;

    public string PlanSnapshotJson { get; set; } = string.Empty;

    public DateTime CommittedAtUtc { get; set; }

    public JobEntity Job { get; set; } = null!;
}
