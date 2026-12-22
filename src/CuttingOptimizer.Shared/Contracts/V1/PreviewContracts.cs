using System.Text.Json.Serialization;

namespace CuttingOptimizer.Shared.Contracts.V1;

/// <summary>External v1 request payload for bounded server-side illustrative preview evaluation.</summary>
public sealed record PreviewRequest(
    [property: JsonPropertyName("schemaVersion")] int? SchemaVersion,
    [property: JsonPropertyName("inputRevision")] long? InputRevision,
    [property: JsonPropertyName("unit")] string? Unit,
    [property: JsonPropertyName("settings")] JobSettingsRequest? Settings,
    [property: JsonPropertyName("sampleDemand")] IReadOnlyList<DemandRowRequest?>? SampleDemand,
    [property: JsonPropertyName("activeSetting"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActiveSetting = null,
    [property: JsonPropertyName("sampleLabel"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SampleLabel = null);

/// <summary>Sequential placement outcome for one expanded sample piece instance.</summary>
public sealed record PreviewPlacementOutcomeResponse(
    [property: JsonPropertyName("lineId")] string LineId,
    [property: JsonPropertyName("instanceIndex")] long InstanceIndex,
    [property: JsonPropertyName("length")] LengthValueResponse Length,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("accountedKerf")] LengthValueResponse? AccountedKerf,
    [property: JsonPropertyName("bladeOverhang")] LengthValueResponse? BladeOverhang,
    [property: JsonPropertyName("isExactFit")] bool IsExactFit,
    [property: JsonPropertyName("failureReason")] string? FailureReason);

/// <summary>Annotated segment along the illustrative stock bar; overhang extends past <c>stockLength</c>.</summary>
public sealed record PreviewBarSegmentResponse(
    [property: JsonPropertyName("segmentType")] string SegmentType,
    [property: JsonPropertyName("startPosition")] LengthValueResponse StartPosition,
    [property: JsonPropertyName("endPosition")] LengthValueResponse EndPosition,
    [property: JsonPropertyName("length")] LengthValueResponse Length,
    [property: JsonPropertyName("lineId")] string? LineId,
    [property: JsonPropertyName("instanceIndex")] long? InstanceIndex,
    [property: JsonPropertyName("configuredBladeWidth")] LengthValueResponse? ConfiguredBladeWidth,
    [property: JsonPropertyName("isExactFit")] bool IsExactFit,
    [property: JsonPropertyName("isOverhang")] bool IsOverhang,
    [property: JsonPropertyName("affectedBySettings")] IReadOnlyList<string> AffectedBySettings);

/// <summary>Single-bar material accounting summary matching Domain <c>CuttingBar</c> rules.</summary>
public sealed record PreviewBarSummaryResponse(
    [property: JsonPropertyName("stockLength")] LengthValueResponse StockLength,
    [property: JsonPropertyName("startTrim")] LengthValueResponse StartTrim,
    [property: JsonPropertyName("endTrim")] LengthValueResponse EndTrim,
    [property: JsonPropertyName("usableLength")] LengthValueResponse UsableLength,
    [property: JsonPropertyName("piecesLength")] LengthValueResponse PiecesLength,
    [property: JsonPropertyName("accountedKerf")] LengthValueResponse AccountedKerf,
    [property: JsonPropertyName("configuredBladeWidth")] LengthValueResponse ConfiguredBladeWidth,
    [property: JsonPropertyName("remainingLength")] LengthValueResponse RemainingLength,
    [property: JsonPropertyName("reusableRemnantLength")] LengthValueResponse ReusableRemnantLength,
    [property: JsonPropertyName("scrapLength")] LengthValueResponse ScrapLength,
    [property: JsonPropertyName("discardedLength")] LengthValueResponse DiscardedLength,
    [property: JsonPropertyName("accountedMaterialLength")] LengthValueResponse AccountedMaterialLength,
    [property: JsonPropertyName("isMaterialBalanced")] bool IsMaterialBalanced,
    [property: JsonPropertyName("remainderClassification")] string RemainderClassification);

/// <summary>Per-setting contextual preview explanation metadata.</summary>
public sealed record PreviewSettingFeedbackResponse(
    [property: JsonPropertyName("settingKey")] string SettingKey,
    [property: JsonPropertyName("effectKind")] string EffectKind,
    [property: JsonPropertyName("isApplicable")] bool IsApplicable,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("affectedSegmentTypes")] IReadOnlyList<string> AffectedSegmentTypes);

/// <summary>One candidate plan summary in the illustrative objective tradeoff example.</summary>
public sealed record PreviewObjectiveCandidateSummaryResponse(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("usedBarCount")] int UsedBarCount,
    [property: JsonPropertyName("discardedLength")] LengthValueResponse DiscardedLength,
    [property: JsonPropertyName("reusableRemnants")] IReadOnlyList<LengthValueResponse> ReusableRemnants);

/// <summary>Labeled illustrative 60/35 objective comparison (never a computed optimum for the active request).</summary>
public sealed record PreviewObjectiveWorkedComparisonResponse(
    [property: JsonPropertyName("isIllustrative")] bool IsIllustrative,
    [property: JsonPropertyName("isComputedOptimum")] bool IsComputedOptimum,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("stockLength")] LengthValueResponse StockLength,
    [property: JsonPropertyName("bladeWidth")] LengthValueResponse BladeWidth,
    [property: JsonPropertyName("minReusableRemnant")] LengthValueResponse MinReusableRemnant,
    [property: JsonPropertyName("samplePieces")] IReadOnlyList<LengthValueResponse> SamplePieces,
    [property: JsonPropertyName("candidates")] IReadOnlyList<PreviewObjectiveCandidateSummaryResponse> Candidates,
    [property: JsonPropertyName("barsThenWastePreferredLabel")] string BarsThenWastePreferredLabel,
    [property: JsonPropertyName("wasteThenBarsPreferredLabel")] string WasteThenBarsPreferredLabel,
    [property: JsonPropertyName("explanation")] string Explanation);

/// <summary>One kerf accounting and boundary-policy outcome in the illustrative 100/3/99 example.</summary>
public sealed record PreviewBoundaryPolicyCaseResponse(
    [property: JsonPropertyName("kerfAccountingMode")] string KerfAccountingMode,
    [property: JsonPropertyName("actualCutBoundaryPolicy")] string ActualCutBoundaryPolicy,
    [property: JsonPropertyName("isFeasible")] bool IsFeasible,
    [property: JsonPropertyName("accountedKerf")] LengthValueResponse? AccountedKerf,
    [property: JsonPropertyName("bladeOverhang")] LengthValueResponse? BladeOverhang,
    [property: JsonPropertyName("remainingLength")] LengthValueResponse? RemainingLength,
    [property: JsonPropertyName("failureReason")] string? FailureReason,
    [property: JsonPropertyName("explanation")] string Explanation);

/// <summary>Labeled illustrative 100/3/99 boundary-policy comparison evaluated via Domain rules.</summary>
public sealed record PreviewBoundaryPolicyExampleResponse(
    [property: JsonPropertyName("isIllustrative")] bool IsIllustrative,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("stockLength")] LengthValueResponse StockLength,
    [property: JsonPropertyName("bladeWidth")] LengthValueResponse BladeWidth,
    [property: JsonPropertyName("pieceLength")] LengthValueResponse PieceLength,
    [property: JsonPropertyName("cases")] IReadOnlyList<PreviewBoundaryPolicyCaseResponse> Cases,
    [property: JsonPropertyName("explanation")] string Explanation);

/// <summary>External v1 response envelope for bounded illustrative single-bar preview evaluation.</summary>
public sealed record PreviewResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("inputRevision")] long InputRevision,
    [property: JsonPropertyName("isIllustrative")] bool IsIllustrative,
    [property: JsonPropertyName("isOptimizationResult")] bool IsOptimizationResult,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("activeSetting")] string? ActiveSetting,
    [property: JsonPropertyName("sampleLabel")] string SampleLabel,
    [property: JsonPropertyName("evaluationStatus")] string EvaluationStatus,
    [property: JsonPropertyName("effectiveSettings")] EffectiveSettingsResponse EffectiveSettings,
    [property: JsonPropertyName("effectiveLimits")] EffectiveExecutionLimitsResponse EffectiveLimits,
    [property: JsonPropertyName("sampleDemand")] IReadOnlyList<DemandRowResponse> SampleDemand,
    [property: JsonPropertyName("placements")] IReadOnlyList<PreviewPlacementOutcomeResponse> Placements,
    [property: JsonPropertyName("bar")] PreviewBarSummaryResponse Bar,
    [property: JsonPropertyName("segments")] IReadOnlyList<PreviewBarSegmentResponse> Segments,
    [property: JsonPropertyName("settingFeedback")] IReadOnlyList<PreviewSettingFeedbackResponse> SettingFeedback,
    [property: JsonPropertyName("objectiveWorkedComparison")] PreviewObjectiveWorkedComparisonResponse ObjectiveWorkedComparison,
    [property: JsonPropertyName("boundaryPolicyExample")] PreviewBoundaryPolicyExampleResponse BoundaryPolicyExample,
    [property: JsonPropertyName("textSummary")] string TextSummary);
