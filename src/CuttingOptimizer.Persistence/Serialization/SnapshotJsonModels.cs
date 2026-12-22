using System.Text.Json.Serialization;

namespace CuttingOptimizer.Persistence.Serialization;

/// <summary>Versioned JSONB persistence DTO for <c>CuttingProblem</c> snapshots.</summary>
public sealed class ProblemSnapshotJson
{
    [JsonRequired]
    public int SchemaVersion { get; set; }

    [JsonRequired]
    public string Material { get; set; } = string.Empty;

    [JsonRequired]
    public string Profile { get; set; } = string.Empty;

    [JsonRequired]
    public CuttingSettingsSnapshotJson Settings { get; set; } = null!;

    [JsonRequired]
    public List<RequiredPieceSnapshotJson> Pieces { get; set; } = [];
}

/// <summary>Versioned JSONB persistence DTO for <c>CuttingSettings</c> using exact <see cref="long"/> internal units.</summary>
public sealed class CuttingSettingsSnapshotJson
{
    [JsonRequired]
    public string UnitSymbol { get; set; } = string.Empty;

    [JsonRequired]
    public long StockLengthInternalUnits { get; set; }

    [JsonRequired]
    public long BladeWidthInternalUnits { get; set; }

    [JsonRequired]
    public string KerfAccountingMode { get; set; } = string.Empty;

    [JsonRequired]
    public string BoundaryPolicy { get; set; } = string.Empty;

    [JsonRequired]
    public long StartTrimInternalUnits { get; set; }

    [JsonRequired]
    public long EndTrimInternalUnits { get; set; }

    [JsonRequired]
    public long MinimumReusableLengthInternalUnits { get; set; }

    [JsonRequired]
    public string Objective { get; set; } = string.Empty;
}

/// <summary>Versioned JSONB persistence DTO for an unexpanded demanded piece row.</summary>
public sealed class RequiredPieceSnapshotJson
{
    [JsonRequired]
    public string LineId { get; set; } = string.Empty;

    [JsonRequired]
    public long LengthInternalUnits { get; set; }

    [JsonRequired]
    public long Quantity { get; set; }
}

/// <summary>Versioned JSONB persistence DTO for <c>EffectiveExecutionLimits</c> preserving exact 100 ns ticks.</summary>
public sealed class EffectiveLimitsSnapshotJson
{
    [JsonRequired]
    public int SchemaVersion { get; set; }

    [JsonRequired]
    public long CandidateEvaluations { get; set; }

    [JsonRequired]
    public long ExecutionTimeTicks { get; set; }
}

/// <summary>Versioned JSONB persistence DTO for an immutable validated <c>CuttingPlan</c>.</summary>
public sealed class CuttingPlanSnapshotJson
{
    [JsonRequired]
    public int SchemaVersion { get; set; }

    [JsonRequired]
    public string Material { get; set; } = string.Empty;

    [JsonRequired]
    public string Profile { get; set; } = string.Empty;

    [JsonRequired]
    public CuttingSettingsSnapshotJson Settings { get; set; } = null!;

    [JsonRequired]
    public List<RequiredPieceSnapshotJson> Pieces { get; set; } = [];

    [JsonRequired]
    public string AlgorithmName { get; set; } = string.Empty;

    [JsonRequired]
    public string AlgorithmVersion { get; set; } = string.Empty;

    public string? SolverTerminationReason { get; set; }

    [JsonRequired]
    public bool OptimalityProven { get; set; }

    [JsonRequired]
    public List<CuttingPlanBarSnapshotJson> Bars { get; set; } = [];

    [JsonRequired]
    public CuttingPlanTotalsSnapshotJson Totals { get; set; } = null!;
}

/// <summary>Versioned JSONB persistence DTO for one used bar and its replayed accounting.</summary>
public sealed class CuttingPlanBarSnapshotJson
{
    [JsonRequired]
    public int BarIndex { get; set; }

    [JsonRequired]
    public long StockLengthInternalUnits { get; set; }

    [JsonRequired]
    public long StartTrimInternalUnits { get; set; }

    [JsonRequired]
    public long EndTrimInternalUnits { get; set; }

    [JsonRequired]
    public long UsableLengthInternalUnits { get; set; }

    [JsonRequired]
    public long PiecesLengthInternalUnits { get; set; }

    [JsonRequired]
    public long AccountedKerfInternalUnits { get; set; }

    [JsonRequired]
    public long RemainingLengthInternalUnits { get; set; }

    [JsonRequired]
    public long ReusableRemnantLengthInternalUnits { get; set; }

    [JsonRequired]
    public long ScrapLengthInternalUnits { get; set; }

    [JsonRequired]
    public long DiscardedLengthInternalUnits { get; set; }

    [JsonRequired]
    public long PieceCount { get; set; }

    [JsonRequired]
    public List<PlacedPieceSnapshotJson> Placements { get; set; } = [];
}

/// <summary>Versioned JSONB persistence DTO for one placed piece instance on a bar.</summary>
public sealed class PlacedPieceSnapshotJson
{
    [JsonRequired]
    public string LineId { get; set; } = string.Empty;

    [JsonRequired]
    public long InstanceIndex { get; set; }

    [JsonRequired]
    public long LengthInternalUnits { get; set; }

    [JsonRequired]
    public long AccountedKerfInternalUnits { get; set; }
}

/// <summary>Versioned JSONB persistence DTO for aggregate cutting plan totals in exact internal units.</summary>
public sealed class CuttingPlanTotalsSnapshotJson
{
    [JsonRequired]
    public int UsedBarCount { get; set; }

    [JsonRequired]
    public long TotalPieceCount { get; set; }

    [JsonRequired]
    public long TotalStockInternalUnits { get; set; }

    [JsonRequired]
    public long TotalStartTrimInternalUnits { get; set; }

    [JsonRequired]
    public long TotalEndTrimInternalUnits { get; set; }

    [JsonRequired]
    public long TotalPiecesInternalUnits { get; set; }

    [JsonRequired]
    public long TotalAccountedKerfInternalUnits { get; set; }

    [JsonRequired]
    public long TotalRemainingInternalUnits { get; set; }

    [JsonRequired]
    public long TotalReusableRemnantInternalUnits { get; set; }

    [JsonRequired]
    public long TotalScrapInternalUnits { get; set; }

    [JsonRequired]
    public long TotalDiscardedInternalUnits { get; set; }
}
