namespace CuttingOptimizer.Domain.Settings;

/// <summary>Determines when an allocation consumes blade-width material.</summary>
public enum KerfAccountingMode
{
    /// <summary>Exact fits consume no additional kerf; other cuts follow the boundary policy.</summary>
    ActualCut,

    /// <summary>Every piece must fit with a full kerf, including pieces equal to the remaining stock.</summary>
    ConservativePerPiece
}
