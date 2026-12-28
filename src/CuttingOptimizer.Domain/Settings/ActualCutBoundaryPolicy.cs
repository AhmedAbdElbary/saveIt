namespace CuttingOptimizer.Domain.Settings;

/// <summary>Controls blade overhang for non-exact actual cuts at the stock boundary.</summary>
public enum ActualCutBoundaryPolicy
{
    /// <summary>Requires the piece and full blade width to fit in the remaining stock.</summary>
    RequireFullKerf,

    /// <summary>Allows overhang and charges only removed stock; valid only with actual-cut accounting.</summary>
    AllowPartialKerfAtStockEnd
}
