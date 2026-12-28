using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Candidate piece instance placement supplied to full-plan validation.</summary>
public sealed class CandidatePlacement(string? lineId, long instanceIndex, Length length)
{
    public string? LineId { get; } = lineId;
    public long InstanceIndex { get; } = instanceIndex;
    public Length Length { get; } = length;
}

/// <summary>Candidate used bar containing ordered placements.</summary>
public sealed class CandidateBar(IEnumerable<CandidatePlacement?>? placements)
{
    public IEnumerable<CandidatePlacement?>? Placements { get; } = placements;
}

/// <summary>Candidate plan snapshot validated against a problem before creating a <see cref="CuttingPlan"/>.</summary>
public sealed class CuttingPlanCandidate(
    string? material, string? profile, CuttingSettings? settings, IEnumerable<CandidateBar?>? bars,
    string? algorithmName, string? algorithmVersion, SolverTerminationReason? solverTerminationReason = null,
    bool isComplete = true, bool optimalityProven = false, CuttingPlanTotals? claimedTotals = null)
{
    public string? Material { get; } = material;
    public string? Profile { get; } = profile;
    public CuttingSettings? Settings { get; } = settings;
    public IEnumerable<CandidateBar?>? Bars { get; } = bars;
    public string? AlgorithmName { get; } = algorithmName;
    public string? AlgorithmVersion { get; } = algorithmVersion;
    public SolverTerminationReason? SolverTerminationReason { get; } = solverTerminationReason;
    public bool IsComplete { get; } = isComplete;
    public bool OptimalityProven { get; } = optimalityProven;
    public CuttingPlanTotals? ClaimedTotals { get; } = claimedTotals;

    /// <summary>Creates a candidate snapshot pre-populated with the problem's material, profile, and settings.</summary>
    public static CuttingPlanCandidate FromProblem(
        CuttingProblem problem, IEnumerable<CandidateBar?>? bars, string? algorithmName, string? algorithmVersion,
        SolverTerminationReason? solverTerminationReason = null, bool isComplete = true,
        bool optimalityProven = false, CuttingPlanTotals? claimedTotals = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new CuttingPlanCandidate(
            problem.Material, problem.Profile, problem.Settings, bars, algorithmName, algorithmVersion,
            solverTerminationReason, isComplete, optimalityProven, claimedTotals);
    }
}
