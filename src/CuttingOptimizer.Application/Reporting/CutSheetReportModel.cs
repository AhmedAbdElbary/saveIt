using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Application.Reporting;

/// <summary>Immutable effective cutting settings snapshot projected for PDF reporting.</summary>
public sealed class CutSheetEffectiveSettings
{
    internal CutSheetEffectiveSettings(
        LengthUnit unit,
        Length stockLength,
        Length bladeWidth,
        KerfAccountingMode kerfAccountingMode,
        ActualCutBoundaryPolicy boundaryPolicy,
        Length startTrim,
        Length endTrim,
        Length usableLength,
        Length minimumReusableLength,
        OptimizationObjective objective)
    {
        Unit = unit;
        StockLength = stockLength;
        BladeWidth = bladeWidth;
        KerfAccountingMode = kerfAccountingMode;
        BoundaryPolicy = boundaryPolicy;
        StartTrim = startTrim;
        EndTrim = endTrim;
        UsableLength = usableLength;
        MinimumReusableLength = minimumReusableLength;
        Objective = objective;
    }

    public LengthUnit Unit { get; }
    public Length StockLength { get; }
    public Length BladeWidth { get; }
    public KerfAccountingMode KerfAccountingMode { get; }
    public ActualCutBoundaryPolicy BoundaryPolicy { get; }
    public Length StartTrim { get; }
    public Length EndTrim { get; }
    public Length UsableLength { get; }
    public Length MinimumReusableLength { get; }
    public OptimizationObjective Objective { get; }
}

/// <summary>Canonical demand row ordered by ordinal line ID.</summary>
public sealed class CutSheetDemandRow
{
    internal CutSheetDemandRow(string lineId, Length length, long quantity)
    {
        LineId = lineId;
        Length = length;
        Quantity = quantity;
    }

    public string LineId { get; }
    public Length Length { get; }
    public long Quantity { get; }
}

/// <summary>Single placed piece instance on a used bar with explicit kerf-boundary classification.</summary>
public sealed class CutSheetPlacedPiece
{
    internal CutSheetPlacedPiece(
        int sequenceNumber,
        string lineId,
        long instanceIndex,
        Length length,
        Length accountedKerf,
        bool isExactFitZeroKerf,
        bool isPartialKerfOverhang,
        Length bladeOverhangLength)
    {
        SequenceNumber = sequenceNumber;
        LineId = lineId;
        InstanceIndex = instanceIndex;
        Length = length;
        AccountedKerf = accountedKerf;
        IsExactFitZeroKerf = isExactFitZeroKerf;
        IsPartialKerfOverhang = isPartialKerfOverhang;
        BladeOverhangLength = bladeOverhangLength;
    }

    public int SequenceNumber { get; }
    public string LineId { get; }
    public long InstanceIndex { get; }
    public Length Length { get; }
    public Length AccountedKerf { get; }
    public bool IsExactFitZeroKerf { get; }
    public bool IsPartialKerfOverhang { get; }
    public Length BladeOverhangLength { get; }
}

/// <summary>Used stock bar projection with ordered placements and replayed material accounting.</summary>
public sealed class CutSheetBar
{
    internal CutSheetBar(
        int barIndex,
        Length stockLength,
        Length startTrim,
        Length endTrim,
        Length usableLength,
        Length piecesLength,
        Length accountedKerf,
        Length remainingLength,
        Length reusableRemnantLength,
        Length scrapLength,
        Length discardedLength,
        IReadOnlyList<CutSheetPlacedPiece> placements)
    {
        BarIndex = barIndex;
        StockLength = stockLength;
        StartTrim = startTrim;
        EndTrim = endTrim;
        UsableLength = usableLength;
        PiecesLength = piecesLength;
        AccountedKerf = accountedKerf;
        RemainingLength = remainingLength;
        ReusableRemnantLength = reusableRemnantLength;
        ScrapLength = scrapLength;
        DiscardedLength = discardedLength;
        Placements = placements;
    }

    public int BarIndex { get; }
    public Length StockLength { get; }
    public Length StartTrim { get; }
    public Length EndTrim { get; }
    public Length UsableLength { get; }
    public Length PiecesLength { get; }
    public Length AccountedKerf { get; }
    public Length RemainingLength { get; }
    public Length ReusableRemnantLength { get; }
    public Length ScrapLength { get; }
    public Length DiscardedLength { get; }
    public IReadOnlyList<CutSheetPlacedPiece> Placements { get; }
}

/// <summary>Aggregate plan totals in exact internal units (1,600 per mm).</summary>
public sealed class CutSheetTotals
{
    internal CutSheetTotals(
        int usedBarCount,
        long totalPieceCount,
        long totalStockInternalUnits,
        long totalStartTrimInternalUnits,
        long totalEndTrimInternalUnits,
        long totalTrimsInternalUnits,
        long totalPiecesInternalUnits,
        long totalAccountedKerfInternalUnits,
        long totalRemainingInternalUnits,
        long totalReusableRemnantInternalUnits,
        long totalScrapInternalUnits,
        long totalDiscardedInternalUnits)
    {
        UsedBarCount = usedBarCount;
        TotalPieceCount = totalPieceCount;
        TotalStockInternalUnits = totalStockInternalUnits;
        TotalStartTrimInternalUnits = totalStartTrimInternalUnits;
        TotalEndTrimInternalUnits = totalEndTrimInternalUnits;
        TotalTrimsInternalUnits = totalTrimsInternalUnits;
        TotalPiecesInternalUnits = totalPiecesInternalUnits;
        TotalAccountedKerfInternalUnits = totalAccountedKerfInternalUnits;
        TotalRemainingInternalUnits = totalRemainingInternalUnits;
        TotalReusableRemnantInternalUnits = totalReusableRemnantInternalUnits;
        TotalScrapInternalUnits = totalScrapInternalUnits;
        TotalDiscardedInternalUnits = totalDiscardedInternalUnits;
    }

    public int UsedBarCount { get; }
    public long TotalPieceCount { get; }
    public long TotalStockInternalUnits { get; }
    public long TotalStartTrimInternalUnits { get; }
    public long TotalEndTrimInternalUnits { get; }
    public long TotalTrimsInternalUnits { get; }
    public long TotalPiecesInternalUnits { get; }
    public long TotalAccountedKerfInternalUnits { get; }
    public long TotalRemainingInternalUnits { get; }
    public long TotalReusableRemnantInternalUnits { get; }
    public long TotalScrapInternalUnits { get; }
    public long TotalDiscardedInternalUnits { get; }
}

/// <summary>Immutable snapshot model consumed by cut-sheet PDF renderers.</summary>
public sealed class CutSheetReportModel
{
    /// <summary>Snapshot schema version matching the frozen v1 result contract.</summary>
    public const int CurrentSchemaVersion = 1;

    private CutSheetReportModel(
        Guid jobId,
        JobStatus status,
        JobTerminationReason committedTerminationReason,
        SolverTerminationReason? rawSolverTerminationReason,
        DateTime committedAtUtc,
        string algorithmName,
        string algorithmVersion,
        bool optimalityProven,
        string material,
        string profile,
        LengthUnit unit,
        CutSheetEffectiveSettings effectiveSettings,
        EffectiveExecutionLimits effectiveLimits,
        IReadOnlyList<CutSheetDemandRow> demand,
        IReadOnlyList<CutSheetBar> bars,
        CutSheetTotals totals)
    {
        SchemaVersion = CurrentSchemaVersion;
        JobId = jobId;
        Status = status;
        CommittedTerminationReason = committedTerminationReason;
        RawSolverTerminationReason = rawSolverTerminationReason;
        CommittedAtUtc = committedAtUtc;
        AlgorithmName = algorithmName;
        AlgorithmVersion = algorithmVersion;
        OptimalityProven = optimalityProven;
        Material = material;
        Profile = profile;
        Unit = unit;
        EffectiveSettings = effectiveSettings;
        EffectiveLimits = effectiveLimits;
        Demand = demand;
        Bars = bars;
        Totals = totals;
    }

    public int SchemaVersion { get; }
    public Guid JobId { get; }
    public JobStatus Status { get; }

    public bool IsInterrupted
    {
        get
        {
            return Status is JobStatus.Cancelled or JobStatus.TimedOut;
        }
    }

    public JobTerminationReason CommittedTerminationReason { get; }
    public SolverTerminationReason? RawSolverTerminationReason { get; }
    public DateTime CommittedAtUtc { get; }
    public string AlgorithmName { get; }
    public string AlgorithmVersion { get; }
    public bool OptimalityProven { get; }
    public string Material { get; }
    public string Profile { get; }
    public LengthUnit Unit { get; }
    public CutSheetEffectiveSettings EffectiveSettings { get; }
    public EffectiveExecutionLimits EffectiveLimits { get; }
    public IReadOnlyList<CutSheetDemandRow> Demand { get; }
    public IReadOnlyList<CutSheetBar> Bars { get; }
    public CutSheetTotals Totals { get; }

    /// <summary>
    /// Validates and projects a committed job result snapshot into an immutable cut-sheet report model.
    /// </summary>
    public static CutSheetReportModel FromCommittedResult(CommittedJobResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var plan = result.Plan ?? throw new ArgumentException("Committed job result must contain a cutting plan.", nameof(result));
        var settings = plan.Settings ?? throw new ArgumentException("Cutting plan must contain effective settings.", nameof(result));
        var unit = settings.Unit ?? throw new ArgumentException("Effective settings must declare an explicit display unit.", nameof(result));

        if (!Enum.IsDefined(result.CommittedTerminationReason))
        {
            throw new ArgumentOutOfRangeException(nameof(result), "Committed termination reason is not defined.");
        }

        if (result.RawSolverTerminationReason.HasValue && !Enum.IsDefined(result.RawSolverTerminationReason.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(result), "Raw solver termination reason is not defined.");
        }

        if (string.IsNullOrWhiteSpace(plan.AlgorithmName))
        {
            throw new ArgumentException("Cutting plan must specify an algorithm name.", nameof(result));
        }

        if (string.IsNullOrWhiteSpace(plan.AlgorithmVersion))
        {
            throw new ArgumentException("Cutting plan must specify an algorithm version.", nameof(result));
        }

        if (string.IsNullOrWhiteSpace(plan.Material))
        {
            throw new ArgumentException("Cutting plan must specify a material name.", nameof(result));
        }

        if (string.IsNullOrWhiteSpace(plan.Profile))
        {
            throw new ArgumentException("Cutting plan must specify a profile name.", nameof(result));
        }

        var usableInternalUnits = checked(
            settings.StockLength.InternalValue - settings.StartTrim.InternalValue - settings.EndTrim.InternalValue);
        if (usableInternalUnits <= 0)
        {
            throw new ArgumentException("Effective settings must yield a positive usable stock length.", nameof(result));
        }

        var effectiveSettings = new CutSheetEffectiveSettings(
            unit,
            WithDisplayUnit(settings.StockLength, unit),
            WithDisplayUnit(settings.BladeWidth, unit),
            settings.KerfAccountingMode,
            settings.BoundaryPolicy,
            WithDisplayUnit(settings.StartTrim, unit),
            WithDisplayUnit(settings.EndTrim, unit),
            LengthOperations.FromInternalUnits(usableInternalUnits, unit, allowZero: false),
            WithDisplayUnit(settings.MinimumReusableLength, unit),
            settings.Objective);

        var demand = BuildDemandRows(plan.Pieces, unit);
        var bars = BuildBars(plan.Bars, effectiveSettings);
        var totals = BuildAndValidateTotals(plan.Totals, bars);

        return new CutSheetReportModel(
            result.JobId,
            result.Status,
            result.CommittedTerminationReason,
            result.RawSolverTerminationReason,
            result.CommittedAtUtc,
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            plan.OptimalityProven,
            plan.Material,
            plan.Profile,
            unit,
            effectiveSettings,
            result.EffectiveLimits,
            demand,
            bars,
            totals);
    }

    private static IReadOnlyList<CutSheetDemandRow> BuildDemandRows(
        IReadOnlyList<RequiredPiece> pieces,
        LengthUnit unit)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        if (pieces.Count == 0)
        {
            throw new ArgumentException("Cutting plan must contain at least one demand row.", nameof(pieces));
        }

        var rows = new CutSheetDemandRow[pieces.Count];
        for (var index = 0; index < pieces.Count; index++)
        {
            var piece = pieces[index] ?? throw new ArgumentException("Demand rows must not contain null entries.", nameof(pieces));
            if (string.IsNullOrWhiteSpace(piece.LineId))
            {
                throw new ArgumentException("Demand rows must specify a non-blank line ID.", nameof(pieces));
            }

            rows[index] = new CutSheetDemandRow(
                piece.LineId,
                WithDisplayUnit(piece.Length, unit),
                piece.Quantity);
        }

        Array.Sort(rows, static (left, right) =>
        {
            return StringComparer.Ordinal.Compare(left.LineId, right.LineId);
        });

        return Array.AsReadOnly(rows);
    }

    private static IReadOnlyList<CutSheetBar> BuildBars(
        IReadOnlyList<CuttingPlanBar> planBars,
        CutSheetEffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(planBars);
        if (planBars.Count == 0)
        {
            throw new ArgumentException("Cutting plan must contain at least one used bar.", nameof(planBars));
        }

        var unit = settings.Unit;
        var projected = new CutSheetBar[planBars.Count];
        for (var barPos = 0; barPos < planBars.Count; barPos++)
        {
            var sourceBar = planBars[barPos] ?? throw new ArgumentException("Plan bars must not contain null entries.", nameof(planBars));
            var accounting = sourceBar.Accounting ?? throw new ArgumentException("Plan bar accounting is required.", nameof(planBars));

            ValidateBarBalance(sourceBar.BarIndex, accounting);

            var placements = BuildPlacements(sourceBar.Placements, accounting, settings);
            projected[barPos] = new CutSheetBar(
                sourceBar.BarIndex,
                WithDisplayUnit(accounting.StockLength, unit),
                WithDisplayUnit(accounting.StartTrim, unit),
                WithDisplayUnit(accounting.EndTrim, unit),
                WithDisplayUnit(accounting.UsableLength, unit),
                WithDisplayUnit(accounting.PiecesLength, unit),
                WithDisplayUnit(accounting.AccountedKerf, unit),
                WithDisplayUnit(accounting.RemainingLength, unit),
                WithDisplayUnit(accounting.ReusableRemnantLength, unit),
                WithDisplayUnit(accounting.ScrapLength, unit),
                WithDisplayUnit(accounting.DiscardedLength, unit),
                placements);
        }

        return Array.AsReadOnly(projected);
    }

    private static IReadOnlyList<CutSheetPlacedPiece> BuildPlacements(
        IReadOnlyList<PlacedPiece> sourcePlacements,
        CuttingBar accounting,
        CutSheetEffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(sourcePlacements);

        var unit = settings.Unit;
        var bladeWidth = settings.BladeWidth.InternalValue;
        var remainingBefore = accounting.UsableLength.InternalValue;
        var result = new CutSheetPlacedPiece[sourcePlacements.Count];

        for (var index = 0; index < sourcePlacements.Count; index++)
        {
            var placement = sourcePlacements[index] ?? throw new ArgumentException("Bar placements must not contain null entries.", nameof(sourcePlacements));
            var pieceValue = placement.Length.InternalValue;
            var kerfValue = placement.AccountedKerf.InternalValue;

            if (pieceValue <= 0 || kerfValue < 0)
            {
                throw new ArgumentException("Placement lengths must be positive and accounted kerf non-negative.", nameof(sourcePlacements));
            }

            var isExactFitZeroKerf =
                settings.KerfAccountingMode == KerfAccountingMode.ActualCut
                && pieceValue == remainingBefore
                && kerfValue == 0;

            var isPartialKerfOverhang =
                settings.KerfAccountingMode == KerfAccountingMode.ActualCut
                && settings.BoundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd
                && !isExactFitZeroKerf
                && kerfValue < bladeWidth;

            var overhangInternalUnits = isPartialKerfOverhang
                ? checked(bladeWidth - kerfValue)
                : 0L;

            remainingBefore = checked(remainingBefore - pieceValue - kerfValue);
            if (remainingBefore < 0)
            {
                throw new ArgumentException("Placement sequence exceeds bar usable length.", nameof(sourcePlacements));
            }

            result[index] = new CutSheetPlacedPiece(
                index + 1,
                placement.LineId,
                placement.InstanceIndex,
                WithDisplayUnit(placement.Length, unit),
                WithDisplayUnit(placement.AccountedKerf, unit),
                isExactFitZeroKerf,
                isPartialKerfOverhang,
                LengthOperations.FromInternalUnits(overhangInternalUnits, unit, allowZero: true));
        }

        if (remainingBefore != accounting.RemainingLength.InternalValue)
        {
            throw new ArgumentException(
                "Placement sequence remaining length does not match bar accounting.",
                nameof(sourcePlacements));
        }

        return Array.AsReadOnly(result);
    }

    private static void ValidateBarBalance(int barIndex, CuttingBar accounting)
    {
        var expectedStock = checked(
            accounting.StartTrim.InternalValue
            + accounting.EndTrim.InternalValue
            + accounting.PiecesLength.InternalValue
            + accounting.AccountedKerf.InternalValue
            + accounting.RemainingLength.InternalValue);

        if (expectedStock != accounting.StockLength.InternalValue)
        {
            throw new ArgumentException(
                $"Bar {barIndex} violates material balance: stock does not equal trims + pieces + kerf + remainder.");
        }

        var expectedDiscarded = checked(
            accounting.StartTrim.InternalValue
            + accounting.EndTrim.InternalValue
            + accounting.AccountedKerf.InternalValue
            + accounting.ScrapLength.InternalValue);

        if (expectedDiscarded != accounting.DiscardedLength.InternalValue)
        {
            throw new ArgumentException(
                $"Bar {barIndex} violates discarded material balance: discarded does not equal trims + kerf + scrap.");
        }
    }

    private static CutSheetTotals BuildAndValidateTotals(
        CuttingPlanTotals totals,
        IReadOnlyList<CutSheetBar> bars)
    {
        ArgumentNullException.ThrowIfNull(totals);

        if (totals.UsedBarCount != bars.Count)
        {
            throw new ArgumentException("Plan totals used bar count does not match bar collection length.", nameof(totals));
        }

        var countedPieces = 0L;
        for (var index = 0; index < bars.Count; index++)
        {
            countedPieces = checked(countedPieces + bars[index].Placements.Count);
        }

        if (totals.TotalPieceCount != countedPieces)
        {
            throw new ArgumentException("Plan totals piece count does not match total placements.", nameof(totals));
        }

        var expectedTrims = checked(totals.TotalStartTrimInternalUnits + totals.TotalEndTrimInternalUnits);
        if (expectedTrims != totals.TotalTrimsInternalUnits)
        {
            throw new ArgumentException("Plan totals trims sum does not match start + end trims.", nameof(totals));
        }

        var expectedStock = checked(
            expectedTrims
            + totals.TotalPiecesInternalUnits
            + totals.TotalAccountedKerfInternalUnits
            + totals.TotalRemainingInternalUnits);
        if (expectedStock != totals.TotalStockInternalUnits)
        {
            throw new ArgumentException(
                "Plan totals violate material balance: stock does not equal trims + pieces + kerf + remainder.",
                nameof(totals));
        }

        var expectedDiscarded = checked(
            expectedTrims
            + totals.TotalAccountedKerfInternalUnits
            + totals.TotalScrapInternalUnits);
        if (expectedDiscarded != totals.TotalDiscardedInternalUnits)
        {
            throw new ArgumentException(
                "Plan totals violate discarded balance: discarded does not equal trims + kerf + scrap.",
                nameof(totals));
        }

        return new CutSheetTotals(
            totals.UsedBarCount,
            totals.TotalPieceCount,
            totals.TotalStockInternalUnits,
            totals.TotalStartTrimInternalUnits,
            totals.TotalEndTrimInternalUnits,
            totals.TotalTrimsInternalUnits,
            totals.TotalPiecesInternalUnits,
            totals.TotalAccountedKerfInternalUnits,
            totals.TotalRemainingInternalUnits,
            totals.TotalReusableRemnantInternalUnits,
            totals.TotalScrapInternalUnits,
            totals.TotalDiscardedInternalUnits);
    }

    private static Length WithDisplayUnit(Length length, LengthUnit unit)
    {
        return LengthOperations.WithDisplayUnit(length, unit);
    }
}
