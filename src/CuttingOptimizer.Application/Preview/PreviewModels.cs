using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Application.Preview;

/// <summary>Fixed bounded ceilings for illustrative preview evaluation (never replaces server ceilings).</summary>
public static class PreviewLimits
{
    /// <summary>Maximum number of sample demand rows accepted by preview evaluation.</summary>
    public const int MaxSampleRows = 20;

    /// <summary>Maximum total expanded sample piece instances accepted by preview evaluation.</summary>
    public const long MaxExpandedSamplePieces = 32;

    /// <summary>Default disclosure label attached when the caller omits an explicit sample label.</summary>
    public const string DefaultSampleLabel = "Illustrative sample (not job demand)";
}

/// <summary>Configuration setting keys supported for contextual preview focus and explanations.</summary>
public enum PreviewSettingKey
{
    Unit,
    StockLength,
    BladeWidth,
    KerfAccountingMode,
    ActualCutBoundaryPolicy,
    StartTrim,
    EndTrim,
    MinReusableRemnant,
    Objective,
    RequestedLimits
}

/// <summary>Maps <see cref="PreviewSettingKey"/> values to and from frozen camelCase wire names.</summary>
public static class PreviewSettingKeys
{
    private static readonly IReadOnlyDictionary<string, PreviewSettingKey> WireToEnum =
        new Dictionary<string, PreviewSettingKey>(StringComparer.Ordinal)
        {
            ["unit"] = PreviewSettingKey.Unit,
            ["stockLength"] = PreviewSettingKey.StockLength,
            ["bladeWidth"] = PreviewSettingKey.BladeWidth,
            ["kerfAccountingMode"] = PreviewSettingKey.KerfAccountingMode,
            ["actualCutBoundaryPolicy"] = PreviewSettingKey.ActualCutBoundaryPolicy,
            ["startTrim"] = PreviewSettingKey.StartTrim,
            ["endTrim"] = PreviewSettingKey.EndTrim,
            ["minReusableRemnant"] = PreviewSettingKey.MinReusableRemnant,
            ["objective"] = PreviewSettingKey.Objective,
            ["requestedLimits"] = PreviewSettingKey.RequestedLimits
        };

    public static bool TryParse(string? wireName, out PreviewSettingKey key)
    {
        if (wireName is null)
        {
            key = default;
            return false;
        }

        return WireToEnum.TryGetValue(wireName, out key);
    }

    public static string ToWireName(PreviewSettingKey key)
    {
        return key switch
        {
            PreviewSettingKey.Unit => "unit",
            PreviewSettingKey.StockLength => "stockLength",
            PreviewSettingKey.BladeWidth => "bladeWidth",
            PreviewSettingKey.KerfAccountingMode => "kerfAccountingMode",
            PreviewSettingKey.ActualCutBoundaryPolicy => "actualCutBoundaryPolicy",
            PreviewSettingKey.StartTrim => "startTrim",
            PreviewSettingKey.EndTrim => "endTrim",
            PreviewSettingKey.MinReusableRemnant => "minReusableRemnant",
            PreviewSettingKey.Objective => "objective",
            PreviewSettingKey.RequestedLimits => "requestedLimits",
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unsupported preview setting key.")
        };
    }
}

/// <summary>Outcome status of sequential single-bar illustrative placement.</summary>
public enum PreviewEvaluationStatus
{
    Feasible,
    Infeasible
}

/// <summary>Placement outcome for an individual expanded sample piece instance.</summary>
public enum PreviewPlacementStatus
{
    Placed,
    Infeasible,
    NotEvaluated
}

/// <summary>Annotated segment types emitted along the single illustrative stock bar.</summary>
public enum PreviewSegmentType
{
    StartTrim,
    Piece,
    Kerf,
    BladeOverhang,
    ReusableRemnant,
    Scrap,
    EndTrim
}

/// <summary>Classification of a used bar's final remainder.</summary>
public enum PreviewRemainderClassification
{
    None,
    ReusableRemnant,
    Scrap
}

/// <summary>How a configuration setting affects the illustrative preview.</summary>
public enum PreviewSettingEffectKind
{
    Geometric,
    Classification,
    NonGeometric
}

/// <summary>Validated or candidate request passed to <see cref="PreviewEvaluator"/>.</summary>
public sealed record PreviewEvaluationRequest(
    long InputRevision,
    CuttingSettings Settings,
    IReadOnlyList<RequiredPiece> SampleDemand,
    RequestedExecutionLimits? RequestedLimits = null,
    PreviewSettingKey? ActiveSetting = null,
    string? SampleLabel = null);

/// <summary>Outcome of evaluating one expanded sample piece sequentially on the single bar.</summary>
public sealed record PreviewPlacementOutcome(
    string LineId,
    long InstanceIndex,
    Length Length,
    PreviewPlacementStatus Status,
    Length? AccountedKerf,
    Length? BladeOverhang,
    bool IsExactFit,
    PlacementFailureReason? FailureReason);

/// <summary>Exact-coordinate segment along the preview bar; overhang sits past <c>StockLength</c>.</summary>
public sealed record PreviewBarSegment(
    PreviewSegmentType SegmentType,
    long StartInternalUnits,
    long EndInternalUnits,
    long LengthInternalUnits,
    string? LineId,
    long? InstanceIndex,
    Length? ConfiguredBladeWidth,
    bool IsExactFit,
    bool IsOverhang,
    IReadOnlyList<PreviewSettingKey> AffectedBySettings);

/// <summary>Single-bar material balance summary matching <see cref="CuttingBar"/> accounting.</summary>
public sealed record PreviewBarSummary(
    Length StockLength,
    Length StartTrim,
    Length EndTrim,
    Length UsableLength,
    Length PiecesLength,
    Length AccountedKerf,
    Length ConfiguredBladeWidth,
    Length RemainingLength,
    Length ReusableRemnantLength,
    Length ScrapLength,
    Length DiscardedLength,
    Length AccountedMaterialLength,
    bool IsMaterialBalanced,
    PreviewRemainderClassification RemainderClassification);

/// <summary>Contextual explanation metadata for one configuration setting.</summary>
public sealed record PreviewSettingFeedback(
    PreviewSettingKey SettingKey,
    PreviewSettingEffectKind EffectKind,
    bool IsApplicable,
    string Summary,
    IReadOnlyList<PreviewSegmentType> AffectedSegmentTypes);

/// <summary>One candidate bar plan inside the illustrative objective-ranking example.</summary>
public sealed record PreviewObjectiveCandidateSummary(
    string Label,
    int UsedBarCount,
    Length DiscardedLength,
    IReadOnlyList<Length> ReusableRemnants);

/// <summary>Labeled illustrative 60/35 tradeoff ranked by <see cref="CuttingPlanScoring"/>.</summary>
public sealed record PreviewObjectiveWorkedComparison(
    bool IsIllustrative,
    bool IsComputedOptimum,
    LengthUnit Unit,
    Length StockLength,
    Length BladeWidth,
    Length MinimumReusableLength,
    IReadOnlyList<Length> SamplePieces,
    IReadOnlyList<PreviewObjectiveCandidateSummary> Candidates,
    string BarsThenWastePreferredLabel,
    string WasteThenBarsPreferredLabel,
    string Explanation);

/// <summary>One kerf-policy evaluation case in the illustrative 100/3/99 worked example.</summary>
public sealed record PreviewBoundaryPolicyCase(
    KerfAccountingMode KerfAccountingMode,
    ActualCutBoundaryPolicy BoundaryPolicy,
    bool IsFeasible,
    Length? AccountedKerf,
    Length? BladeOverhang,
    Length? RemainingLength,
    PlacementFailureReason? FailureReason,
    string Explanation);

/// <summary>Labeled illustrative 100/3/99 comparison computed via <see cref="CuttingBar.EvaluateFreshBar"/>.</summary>
public sealed record PreviewBoundaryPolicyExample(
    bool IsIllustrative,
    LengthUnit Unit,
    Length StockLength,
    Length BladeWidth,
    Length PieceLength,
    IReadOnlyList<PreviewBoundaryPolicyCase> Cases,
    string Explanation);

/// <summary>Complete pure evaluation result returned by <see cref="PreviewEvaluator"/>.</summary>
public sealed record PreviewEvaluationResult(
    long InputRevision,
    bool IsIllustrative,
    bool IsOptimizationResult,
    LengthUnit Unit,
    PreviewSettingKey? ActiveSetting,
    string SampleLabel,
    PreviewEvaluationStatus EvaluationStatus,
    CuttingSettings EffectiveSettings,
    EffectiveExecutionLimits EffectiveLimits,
    IReadOnlyList<RequiredPiece> SampleDemand,
    IReadOnlyList<PreviewPlacementOutcome> Placements,
    PreviewBarSummary Bar,
    IReadOnlyList<PreviewBarSegment> Segments,
    IReadOnlyList<PreviewSettingFeedback> SettingFeedback,
    PreviewObjectiveWorkedComparison ObjectiveWorkedComparison,
    PreviewBoundaryPolicyExample BoundaryPolicyExample,
    string TextSummary);
