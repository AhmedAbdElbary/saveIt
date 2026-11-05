namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Outcome of evaluating one piece against a bar's current usable remainder.</summary>
public sealed class PlacementEvaluation
{
    private PlacementEvaluation(
        CuttingBar? resultingBar,
        Length? accountedKerf,
        PlacementFailureReason? failureReason)
    {
        ResultingBar = resultingBar;
        AccountedKerf = accountedKerf;
        FailureReason = failureReason;
    }

    /// <summary>Whether the piece fits under the selected accounting and boundary rules.</summary>
    public bool IsFeasible => ResultingBar is not null;

    /// <summary>Updated immutable bar state when feasible; null when the piece does not fit.</summary>
    public CuttingBar? ResultingBar { get; }

    /// <summary>Stock kerf consumed by this placement; null when the piece does not fit.</summary>
    public Length? AccountedKerf { get; }

    /// <summary>Why a valid piece does not fit; null when feasible.</summary>
    public PlacementFailureReason? FailureReason { get; }

    internal static PlacementEvaluation Placed(CuttingBar resultingBar, Length accountedKerf) =>
        new(resultingBar, accountedKerf, null);

    internal static PlacementEvaluation DoesNotFit(PlacementFailureReason reason) =>
        new(null, null, reason);
}

/// <summary>Domain reason a valid piece cannot be placed on the current bar remainder.</summary>
public enum PlacementFailureReason
{
    /// <summary>The piece is longer than the current remainder.</summary>
    PieceExceedsRemaining,

    /// <summary>The full configured kerf does not fit after the piece.</summary>
    FullKerfDoesNotFit
}
