using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>
/// Produces deterministic, fully validated initial 1D cutting-plan seeds for a problem.
/// Does not implement the bounded local-improvement search or complete work-budget controller.
/// </summary>
public interface ICuttingSeedOptimizer
{
    /// <summary>
    /// Generates and selects deterministic feasible seed plans for <paramref name="problem"/>.
    /// </summary>
    /// <param name="problem">Structurally validated 1D cutting problem.</param>
    /// <param name="checkpoint">
    /// Optional cooperative checkpoint seam for future search-budget and interruption control.
    /// When omitted, <see cref="NoOpSeedSearchCheckpoint.Instance"/> is used without budget enforcement.
    /// </param>
    /// <returns>Seed generation outcome carrying validated seeds and any finalized selected plan.</returns>
    CuttingSeedOptimizationResult GenerateSeeds(
        CuttingProblem problem,
        ISeedSearchCheckpoint? checkpoint = null);
}
