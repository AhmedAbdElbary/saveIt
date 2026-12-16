using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Raw solver stop reason reported by an execution attempt; null when never reported.</summary>
public enum SolverTerminationReason
{
    Completed,
    WorkBudgetExhausted,
    Cancelled,
    TimedOut,
    Failed
}

/// <summary>Immutable validated placement of one demanded piece instance onto a bar.</summary>
public sealed class PlacedPiece
{
    internal PlacedPiece(string lineId, long instanceIndex, Length length, Length accountedKerf)
    {
        LineId = lineId;
        InstanceIndex = instanceIndex;
        Length = length;
        AccountedKerf = accountedKerf;
    }
    public string LineId { get; }
    public long InstanceIndex { get; }
    public Length Length { get; }
    public Length AccountedKerf { get; }
}

/// <summary>Immutable used bar in a validated plan with ordered placements and replayed accounting.</summary>
public sealed class CuttingPlanBar
{
    internal CuttingPlanBar(int barIndex, CuttingBar accounting, IReadOnlyList<PlacedPiece> placements)
    {
        BarIndex = barIndex;
        Accounting = accounting;
        Placements = placements;
    }
    public int BarIndex { get; }
    public CuttingBar Accounting { get; }
    public IReadOnlyList<PlacedPiece> Placements { get; }
}

/// <summary>Immutable aggregate material totals in internal units (1,600 per mm).</summary>
public sealed class CuttingPlanTotals(
    int usedBarCount, long totalPieceCount, long totalStockInternalUnits,
    long totalStartTrimInternalUnits, long totalEndTrimInternalUnits, long totalPiecesInternalUnits,
    long totalAccountedKerfInternalUnits, long totalRemainingInternalUnits,
    long totalReusableRemnantInternalUnits, long totalScrapInternalUnits, long totalDiscardedInternalUnits)
{
    public int UsedBarCount { get; } = usedBarCount;
    public long TotalPieceCount { get; } = totalPieceCount;
    public long TotalStockInternalUnits { get; } = totalStockInternalUnits;
    public long TotalStartTrimInternalUnits { get; } = totalStartTrimInternalUnits;
    public long TotalEndTrimInternalUnits { get; } = totalEndTrimInternalUnits;
    public long TotalPiecesInternalUnits { get; } = totalPiecesInternalUnits;
    public long TotalAccountedKerfInternalUnits { get; } = totalAccountedKerfInternalUnits;
    public long TotalRemainingInternalUnits { get; } = totalRemainingInternalUnits;
    public long TotalReusableRemnantInternalUnits { get; } = totalReusableRemnantInternalUnits;
    public long TotalScrapInternalUnits { get; } = totalScrapInternalUnits;
    public long TotalDiscardedInternalUnits { get; } = totalDiscardedInternalUnits;
    public long TotalTrimsInternalUnits { get { return checked(TotalStartTrimInternalUnits + TotalEndTrimInternalUnits); } }
}

/// <summary>Immutable, fully validated 1D cutting plan with effective settings and raw termination metadata.</summary>
public sealed class CuttingPlan
{
    internal CuttingPlan(
        string material, string profile, CuttingSettings settings, IReadOnlyList<RequiredPiece> pieces,
        string algorithmName, string algorithmVersion, SolverTerminationReason? solverTerminationReason,
        IReadOnlyList<CuttingPlanBar> bars, CuttingPlanTotals totals)
    {
        Material = material;
        Profile = profile;
        Settings = settings;
        Pieces = pieces;
        AlgorithmName = algorithmName;
        AlgorithmVersion = algorithmVersion;
        SolverTerminationReason = solverTerminationReason;
        Bars = bars;
        Totals = totals;
    }
    public string Material { get; }
    public string Profile { get; }
    public CuttingSettings Settings { get; }
    public IReadOnlyList<RequiredPiece> Pieces { get; }
    public string AlgorithmName { get; }
    public string AlgorithmVersion { get; }
    public SolverTerminationReason? SolverTerminationReason { get; }
    public bool OptimalityProven { get { return false; } }
    public IReadOnlyList<CuttingPlanBar> Bars { get; }
    public CuttingPlanTotals Totals { get; }
}
