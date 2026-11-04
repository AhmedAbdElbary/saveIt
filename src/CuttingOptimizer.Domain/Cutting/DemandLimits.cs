namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Immutable resource ceilings for structural demand validation, not cutting feasibility.</summary>
public sealed class DemandLimits
{
    public const int DefaultMaximumDemandRows = 1_000;
    public const long DefaultMaximumExpandedPieces = 10_000;

    public static DemandLimits Default { get; } = new();

    public DemandLimits(
        int maximumDemandRows = DefaultMaximumDemandRows,
        long maximumExpandedPieces = DefaultMaximumExpandedPieces)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumDemandRows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumExpandedPieces);
        MaximumDemandRows = maximumDemandRows;
        MaximumExpandedPieces = maximumExpandedPieces;
    }

    /// <summary>Bounds supplied rows and validation memory/work. Raising it admits larger lists, not longer stock.</summary>
    public int MaximumDemandRows { get; }

    /// <summary>Bounds summed quantities before expansion. Raising it admits more physical pieces and potential solver work.</summary>
    public long MaximumExpandedPieces { get; }
}
