namespace CuttingOptimizer.Domain.Settings;

/// <summary>Orders heuristic goals; neither ordering proves global optimality.</summary>
public enum OptimizationObjective
{
    /// <summary>Prioritizes fewer bars, then less discarded material.</summary>
    BarsThenWaste,

    /// <summary>Prioritizes less discarded material, even when that requires more bars.</summary>
    WasteThenBars
}
