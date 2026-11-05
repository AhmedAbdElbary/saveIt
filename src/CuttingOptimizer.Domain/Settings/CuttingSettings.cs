namespace CuttingOptimizer.Domain.Settings;

/// <summary>Immutable physical and policy inputs; construction alone does not validate their compatibility.</summary>
public sealed class CuttingSettings(
    LengthUnit? unit,
    Length stockLength,
    Length bladeWidth,
    KerfAccountingMode kerfAccountingMode,
    Length minimumReusableLength,
    Length startTrim = default,
    Length endTrim = default,
    ActualCutBoundaryPolicy boundaryPolicy = ActualCutBoundaryPolicy.RequireFullKerf,
    OptimizationObjective objective = OptimizationObjective.BarsThenWaste)
{
    /// <summary>Explicit presentation unit; changing it does not change stored physical lengths.</summary>
    public LengthUnit? Unit { get; } = unit;

    /// <summary>Standard stock length before either trim allowance is deducted.</summary>
    public Length StockLength { get; } = stockLength;

    /// <summary>Configured blade width, which may be zero and is not reduced by boundary overhang.</summary>
    public Length BladeWidth { get; } = bladeWidth;

    /// <summary>Rule for charging kerf to each allocation.</summary>
    public KerfAccountingMode KerfAccountingMode { get; } = kerfAccountingMode;

    /// <summary>Inclusive reusable-remainder threshold; zero remainder is never a remnant.</summary>
    public Length MinimumReusableLength { get; } = minimumReusableLength;

    /// <summary>Start allowance including its trimming kerf; defaults to zero.</summary>
    public Length StartTrim { get; } = startTrim;

    /// <summary>Independent end allowance including its trimming kerf; defaults to zero.</summary>
    public Length EndTrim { get; } = endTrim;

    /// <summary>Stock-end treatment for actual cuts; partial kerf is incompatible with conservative accounting.</summary>
    public ActualCutBoundaryPolicy BoundaryPolicy { get; } = boundaryPolicy;

    /// <summary>Ordered heuristic priorities, not a guarantee of global optimality.</summary>
    public OptimizationObjective Objective { get; } = objective;
}
