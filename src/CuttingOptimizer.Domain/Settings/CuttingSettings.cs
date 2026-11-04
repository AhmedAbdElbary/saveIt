namespace CuttingOptimizer.Domain.Settings;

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
    public LengthUnit? Unit { get; } = unit;
    public Length StockLength { get; } = stockLength;
    public Length BladeWidth { get; } = bladeWidth;
    public KerfAccountingMode KerfAccountingMode { get; } = kerfAccountingMode;
    public Length MinimumReusableLength { get; } = minimumReusableLength;
    public Length StartTrim { get; } = startTrim;
    public Length EndTrim { get; } = endTrim;
    public ActualCutBoundaryPolicy BoundaryPolicy { get; } = boundaryPolicy;
    public OptimizationObjective Objective { get; } = objective;
}
