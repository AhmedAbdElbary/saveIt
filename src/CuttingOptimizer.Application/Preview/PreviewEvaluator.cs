using System.Globalization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Preview;

/// <summary>
/// Pure, bounded, single-bar illustrative preview evaluator backed exclusively by shared Domain rules.
/// Has zero dependencies on optimizer, job, persistence, or usage services (TA-022).
/// </summary>
public sealed class PreviewEvaluator
{
    private readonly ServerLimits _serverLimits;

    public PreviewEvaluator(ServerLimits? serverLimits = null)
    {
        _serverLimits = serverLimits ?? ServerLimits.Default;
    }

    /// <summary>Effective server ceilings bounding requested limits and preview sample caps.</summary>
    public ServerLimits ServerLimits
    {
        get
        {
            return _serverLimits;
        }
    }

    /// <summary>
    /// Validates settings and bounded sample demand, then evaluates pieces sequentially on one stock bar.
    /// Invalid inputs return validation errors; valid pieces that do not fit return a feasible=false outcome.
    /// </summary>
    public CreationResult<PreviewEvaluationResult> Evaluate(PreviewEvaluationRequest? request)
    {
        var errors = new List<ValidationError>();
        if (request is null)
        {
            errors.Add(new ValidationError("request", "Preview request is required."));
            return CreationResult<PreviewEvaluationResult>.Failure(errors);
        }

        if (request.InputRevision < 0)
        {
            errors.Add(new ValidationError("inputRevision", "Input revision must be non-negative."));
        }

        if (request.ActiveSetting is { } active && !Enum.IsDefined(active))
        {
            errors.Add(new ValidationError("activeSetting", "An established setting key is required."));
        }

        var sampleLabel = ValidateSampleLabel(request.SampleLabel, errors);

        var barResult = CuttingBar.Create(request.Settings);
        if (!barResult.IsSuccess)
        {
            errors.AddRange(barResult.Errors);
        }

        var limitsResult = EffectiveExecutionLimits.Create(request.RequestedLimits, _serverLimits);
        if (!limitsResult.IsSuccess)
        {
            errors.AddRange(limitsResult.Errors);
        }

        var maxRows = Math.Min(PreviewLimits.MaxSampleRows, _serverLimits.Demand.MaximumDemandRows);
        var maxExpanded = Math.Min(PreviewLimits.MaxExpandedSamplePieces, _serverLimits.Demand.MaximumExpandedPieces);
        var validatedDemand = ValidateSampleDemand(request.SampleDemand, maxRows, maxExpanded, errors);

        if (errors.Count != 0 || !barResult.IsSuccess || !limitsResult.IsSuccess)
        {
            return CreationResult<PreviewEvaluationResult>.Failure(errors);
        }

        var initialBar = barResult.Value!;
        var settings = initialBar.Settings;
        var unit = settings.Unit!;
        var effectiveLimits = limitsResult.Value!;

        var evaluationOutcome = EvaluateSequentially(initialBar, settings, unit, validatedDemand);
        if (evaluationOutcome.Errors.Count != 0)
        {
            return CreationResult<PreviewEvaluationResult>.Failure(evaluationOutcome.Errors);
        }

        var finalBar = evaluationOutcome.FinalBar;
        var remainderClassification = ClassifyRemainder(finalBar);
        var isMaterialBalanced = finalBar.AccountedMaterialLength.InternalValue == finalBar.StockLength.InternalValue;

        var barSummary = new PreviewBarSummary(
            finalBar.StockLength,
            finalBar.StartTrim,
            finalBar.EndTrim,
            finalBar.UsableLength,
            finalBar.PiecesLength,
            finalBar.AccountedKerf,
            settings.BladeWidth,
            finalBar.RemainingLength,
            finalBar.ReusableRemnantLength,
            finalBar.ScrapLength,
            finalBar.DiscardedLength,
            finalBar.AccountedMaterialLength,
            isMaterialBalanced,
            remainderClassification);

        var objectiveExample = BuildObjectiveWorkedComparison();
        var boundaryExample = BuildBoundaryPolicyExample();
        var settingFeedback = BuildSettingFeedback(settings, effectiveLimits, _serverLimits);
        var textSummary = BuildTextSummary(
            sampleLabel,
            evaluationOutcome.Status,
            settings,
            unit,
            barSummary,
            evaluationOutcome.Placements);

        var result = new PreviewEvaluationResult(
            request.InputRevision,
            IsIllustrative: true,
            IsOptimizationResult: false,
            unit,
            request.ActiveSetting,
            sampleLabel,
            evaluationOutcome.Status,
            settings,
            effectiveLimits,
            Array.AsReadOnly(validatedDemand.ToArray()),
            Array.AsReadOnly(evaluationOutcome.Placements.ToArray()),
            barSummary,
            Array.AsReadOnly(evaluationOutcome.Segments.ToArray()),
            settingFeedback,
            objectiveExample,
            boundaryExample,
            textSummary);

        return CreationResult<PreviewEvaluationResult>.Success(result);
    }

    /// <summary>Returns the labeled illustrative 60/35 objective comparison computed strictly from Domain rules.</summary>
    public static PreviewObjectiveWorkedComparison GetReferenceObjectiveComparison()
    {
        return BuildObjectiveWorkedComparison();
    }

    /// <summary>Returns the labeled illustrative 100/3/99 boundary-policy example computed strictly from Domain rules.</summary>
    public static PreviewBoundaryPolicyExample GetReferenceBoundaryPolicyExample()
    {
        return BuildBoundaryPolicyExample();
    }

    /// <summary>
    /// Returns reference contextual guidance for a single setting when the draft is incomplete or invalid.
    /// Does not substitute silent engineering defaults for missing settings.
    /// </summary>
    public static PreviewSettingFeedback GetReferenceSettingFeedback(
        PreviewSettingKey settingKey,
        ServerLimits? serverLimits = null)
    {
        if (!Enum.IsDefined(settingKey))
        {
            throw new ArgumentOutOfRangeException(nameof(settingKey), settingKey, "An established setting key is required.");
        }

        var limits = serverLimits ?? ServerLimits.Default;
        var all = BuildReferenceFeedback(limits);
        foreach (var item in all)
        {
            if (item.SettingKey == settingKey)
            {
                return item;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(settingKey), settingKey, "Unsupported preview setting key.");
    }

    private static string ValidateSampleLabel(string? rawLabel, List<ValidationError> errors)
    {
        if (rawLabel is null)
        {
            return PreviewLimits.DefaultSampleLabel;
        }

        var validation = new NameValidator().Validate(rawLabel, "sampleLabel");
        if (!validation.IsSuccess || string.IsNullOrEmpty(validation.Value))
        {
            errors.AddRange(validation.Errors);
            return PreviewLimits.DefaultSampleLabel;
        }

        return validation.Value;
    }

    private static List<RequiredPiece> ValidateSampleDemand(
        IReadOnlyList<RequiredPiece?>? demand,
        int maxRows,
        long maxExpanded,
        List<ValidationError> errors)
    {
        var validated = new List<RequiredPiece>();
        if (demand is null)
        {
            errors.Add(new ValidationError("sampleDemand", "Sample demand is required."));
            return validated;
        }

        var identifiers = new IdentifierValidator();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        long totalExpanded = 0;
        var count = 0;

        foreach (var row in demand)
        {
            if (count >= maxRows)
            {
                errors.Add(new ValidationError(
                    "sampleDemand",
                    $"Sample demand must not exceed {maxRows} rows."));
                break;
            }

            var field = $"sampleDemand[{count}]";
            count++;

            if (row is null)
            {
                errors.Add(new ValidationError(field, "A sample demand row is required."));
                continue;
            }

            var rowValid = true;
            var idResult = identifiers.Validate(row.LineId, $"{field}.lineId");
            if (!idResult.IsSuccess)
            {
                errors.AddRange(idResult.Errors);
                rowValid = false;
            }
            else if (!seenIds.Add(idResult.Value!))
            {
                errors.Add(new ValidationError(
                    $"{field}.lineId",
                    "Line identifiers must be unique using ordinal comparison."));
                rowValid = false;
            }

            if (row.Length.InternalValue <= 0 || row.Length.InternalValue > LengthOperations.MaxInternalUnits)
            {
                errors.Add(new ValidationError(
                    $"{field}.length",
                    "Length must be positive and within the supported range."));
                rowValid = false;
            }

            if (row.Quantity <= 0)
            {
                errors.Add(new ValidationError(
                    $"{field}.quantity",
                    "Quantity must be a positive integer."));
                rowValid = false;
            }
            else
            {
                var exceedsExpanded = row.Quantity > maxExpanded - totalExpanded;
                if (exceedsExpanded)
                {
                    errors.Add(new ValidationError(
                        "sampleDemand",
                        $"Expanded sample demand must not exceed {maxExpanded} pieces."));
                    rowValid = false;
                    totalExpanded = maxExpanded;
                }
                else
                {
                    totalExpanded = checked(totalExpanded + row.Quantity);
                }
            }

            if (rowValid)
            {
                validated.Add(new RequiredPiece(idResult.Value!, row.Length, row.Quantity));
            }
        }

        if (count == 0)
        {
            errors.Add(new ValidationError("sampleDemand", "At least one sample demand row is required."));
        }

        return validated;
    }

    private static SequentialEvaluationOutcome EvaluateSequentially(
        CuttingBar initialBar,
        CuttingSettings settings,
        LengthUnit unit,
        IReadOnlyList<RequiredPiece> demand)
    {
        var bar = initialBar;
        var placements = new List<PreviewPlacementOutcome>();
        var segments = new List<PreviewBarSegment>();
        var overhangSegments = new List<PreviewBarSegment>();
        var errors = new List<ValidationError>();
        var failed = false;

        long cursor = 0;
        if (bar.StartTrim.InternalValue > 0)
        {
            var startTrimEnd = bar.StartTrim.InternalValue;
            segments.Add(new PreviewBarSegment(
                PreviewSegmentType.StartTrim,
                0,
                startTrimEnd,
                startTrimEnd,
                null,
                null,
                null,
                false,
                false,
                Array.AsReadOnly(new[] { PreviewSettingKey.StartTrim, PreviewSettingKey.StockLength })));
            cursor = startTrimEnd;
        }

        var overhangCursor = bar.StockLength.InternalValue;

        foreach (var row in demand)
        {
            var pieceLength = LengthOperations.WithDisplayUnit(row.Length, unit);
            for (long instanceIndex = 0; instanceIndex < row.Quantity; instanceIndex++)
            {
                if (failed)
                {
                    placements.Add(new PreviewPlacementOutcome(
                        row.LineId!,
                        instanceIndex,
                        pieceLength,
                        PreviewPlacementStatus.NotEvaluated,
                        null,
                        null,
                        false,
                        null));
                    continue;
                }

                var remainingBefore = bar.RemainingLength.InternalValue;
                var evaluation = bar.EvaluatePlacement(pieceLength);
                if (!evaluation.IsSuccess)
                {
                    errors.AddRange(evaluation.Errors);
                    return new SequentialEvaluationOutcome(
                        bar,
                        PreviewEvaluationStatus.Infeasible,
                        placements,
                        segments,
                        errors);
                }

                var outcome = evaluation.Value!;
                if (!outcome.IsFeasible)
                {
                    failed = true;
                    placements.Add(new PreviewPlacementOutcome(
                        row.LineId!,
                        instanceIndex,
                        pieceLength,
                        PreviewPlacementStatus.Infeasible,
                        null,
                        null,
                        false,
                        outcome.FailureReason));
                    continue;
                }

                var accountedKerf = LengthOperations.WithDisplayUnit(outcome.AccountedKerf!.Value, unit);
                var isExactFit = settings.KerfAccountingMode == KerfAccountingMode.ActualCut &&
                                 pieceLength.InternalValue == remainingBefore;
                var overhangInternal =
                    !isExactFit &&
                    settings.KerfAccountingMode == KerfAccountingMode.ActualCut &&
                    settings.BoundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd
                        ? checked(settings.BladeWidth.InternalValue - accountedKerf.InternalValue)
                        : 0;
                Length? overhang = overhangInternal > 0
                    ? LengthOperations.FromInternalUnits(overhangInternal, unit, allowZero: true)
                    : null;

                placements.Add(new PreviewPlacementOutcome(
                    row.LineId!,
                    instanceIndex,
                    pieceLength,
                    PreviewPlacementStatus.Placed,
                    accountedKerf,
                    overhang,
                    isExactFit,
                    null));

                var pieceEnd = checked(cursor + pieceLength.InternalValue);
                segments.Add(new PreviewBarSegment(
                    PreviewSegmentType.Piece,
                    cursor,
                    pieceEnd,
                    pieceLength.InternalValue,
                    row.LineId!,
                    instanceIndex,
                    null,
                    isExactFit,
                    false,
                    Array.AsReadOnly(new[] { PreviewSettingKey.StockLength, PreviewSettingKey.Unit })));
                cursor = pieceEnd;

                if (!isExactFit)
                {
                    var kerfEnd = checked(cursor + accountedKerf.InternalValue);
                    segments.Add(new PreviewBarSegment(
                        PreviewSegmentType.Kerf,
                        cursor,
                        kerfEnd,
                        accountedKerf.InternalValue,
                        row.LineId!,
                        instanceIndex,
                        LengthOperations.WithDisplayUnit(settings.BladeWidth, unit),
                        false,
                        false,
                        Array.AsReadOnly(new[]
                        {
                            PreviewSettingKey.BladeWidth,
                            PreviewSettingKey.KerfAccountingMode,
                            PreviewSettingKey.ActualCutBoundaryPolicy
                        })));
                    cursor = kerfEnd;
                }

                if (overhangInternal > 0)
                {
                    var overhangEnd = checked(overhangCursor + overhangInternal);
                    overhangSegments.Add(new PreviewBarSegment(
                        PreviewSegmentType.BladeOverhang,
                        overhangCursor,
                        overhangEnd,
                        overhangInternal,
                        row.LineId!,
                        instanceIndex,
                        LengthOperations.WithDisplayUnit(settings.BladeWidth, unit),
                        false,
                        true,
                        Array.AsReadOnly(new[]
                        {
                            PreviewSettingKey.BladeWidth,
                            PreviewSettingKey.ActualCutBoundaryPolicy,
                            PreviewSettingKey.KerfAccountingMode
                        })));
                    overhangCursor = overhangEnd;
                }

                bar = outcome.ResultingBar!;
            }
        }

        if (bar.IsUsed && bar.RemainingLength.InternalValue > 0)
        {
            var isReusable = bar.ReusableRemnantLength.InternalValue > 0;
            var remainderEnd = checked(cursor + bar.RemainingLength.InternalValue);
            segments.Add(new PreviewBarSegment(
                isReusable ? PreviewSegmentType.ReusableRemnant : PreviewSegmentType.Scrap,
                cursor,
                remainderEnd,
                bar.RemainingLength.InternalValue,
                null,
                null,
                null,
                false,
                false,
                Array.AsReadOnly(new[] { PreviewSettingKey.MinReusableRemnant, PreviewSettingKey.StockLength })));
        }

        if (bar.EndTrim.InternalValue > 0)
        {
            var endTrimStart = checked(bar.StockLength.InternalValue - bar.EndTrim.InternalValue);
            segments.Add(new PreviewBarSegment(
                PreviewSegmentType.EndTrim,
                endTrimStart,
                bar.StockLength.InternalValue,
                bar.EndTrim.InternalValue,
                null,
                null,
                null,
                false,
                false,
                Array.AsReadOnly(new[] { PreviewSettingKey.EndTrim, PreviewSettingKey.StockLength })));
        }

        segments.AddRange(overhangSegments);

        var status = failed ? PreviewEvaluationStatus.Infeasible : PreviewEvaluationStatus.Feasible;
        return new SequentialEvaluationOutcome(bar, status, placements, segments, errors);
    }

    private static PreviewRemainderClassification ClassifyRemainder(CuttingBar bar)
    {
        if (!bar.IsUsed || bar.RemainingLength.InternalValue == 0)
        {
            return PreviewRemainderClassification.None;
        }

        return bar.ReusableRemnantLength.InternalValue > 0
            ? PreviewRemainderClassification.ReusableRemnant
            : PreviewRemainderClassification.Scrap;
    }

    private static IReadOnlyList<PreviewSettingFeedback> BuildReferenceFeedback(ServerLimits serverLimits)
    {
        var feedback = new[]
        {
            new PreviewSettingFeedback(
                PreviewSettingKey.Unit,
                PreviewSettingEffectKind.NonGeometric,
                true,
                "Formats displayed lengths in mm, cm, or m without changing exact internal physical values (1,600 internal units = 1 mm).",
                Array.AsReadOnly(new[] { PreviewSegmentType.Piece, PreviewSegmentType.StartTrim, PreviewSegmentType.EndTrim, PreviewSegmentType.Kerf, PreviewSegmentType.ReusableRemnant, PreviewSegmentType.Scrap })),
            new PreviewSettingFeedback(
                PreviewSettingKey.StockLength,
                PreviewSettingEffectKind.Geometric,
                true,
                "Sets the original bar length before trims are deducted and controls whether sample pieces fit.",
                Array.AsReadOnly(new[] { PreviewSegmentType.StartTrim, PreviewSegmentType.Piece, PreviewSegmentType.ReusableRemnant, PreviewSegmentType.Scrap, PreviewSegmentType.EndTrim })),
            new PreviewSettingFeedback(
                PreviewSettingKey.BladeWidth,
                PreviewSettingEffectKind.Geometric,
                true,
                "Sets the configured blade width for separating cuts. Zero kerf remains valid and still represents a separating cut between non-exact pieces.",
                Array.AsReadOnly(new[] { PreviewSegmentType.Kerf, PreviewSegmentType.BladeOverhang })),
            new PreviewSettingFeedback(
                PreviewSettingKey.KerfAccountingMode,
                PreviewSettingEffectKind.Geometric,
                true,
                "ActualCut exempts an exact fit from additional kerf; ConservativePerPiece always requires piece length plus full blade width, even when the piece equals the remaining length.",
                Array.AsReadOnly(new[] { PreviewSegmentType.Kerf, PreviewSegmentType.BladeOverhang })),
            new PreviewSettingFeedback(
                PreviewSettingKey.ActualCutBoundaryPolicy,
                PreviewSettingEffectKind.Geometric,
                true,
                "Applies only to ActualCut accounting. RequireFullKerf requires full blade width for non-exact cuts; AllowPartialKerfAtStockEnd permits blade overhang and charges only removed stock material.",
                Array.AsReadOnly(new[] { PreviewSegmentType.Kerf, PreviewSegmentType.BladeOverhang })),
            new PreviewSettingFeedback(
                PreviewSettingKey.StartTrim,
                PreviewSettingEffectKind.Geometric,
                true,
                "Deducts the start allowance before allocating pieces; this allowance already includes its trimming kerf.",
                Array.AsReadOnly(new[] { PreviewSegmentType.StartTrim })),
            new PreviewSettingFeedback(
                PreviewSettingKey.EndTrim,
                PreviewSettingEffectKind.Geometric,
                true,
                "Deducts the end allowance before allocating pieces; this allowance already includes its trimming kerf.",
                Array.AsReadOnly(new[] { PreviewSegmentType.EndTrim })),
            new PreviewSettingFeedback(
                PreviewSettingKey.MinReusableRemnant,
                PreviewSettingEffectKind.Classification,
                true,
                "Classifies a positive final remainder at or above this threshold as reusable remnant; shorter positive remainders are scrap, and zero is neither.",
                Array.AsReadOnly(new[] { PreviewSegmentType.ReusableRemnant, PreviewSegmentType.Scrap })),
            new PreviewSettingFeedback(
                PreviewSettingKey.Objective,
                PreviewSettingEffectKind.NonGeometric,
                true,
                "Heuristic goal (not a geometric bar change): BarsThenWaste ranks fewer bars ahead of less discarded material; WasteThenBars reverses that order and may use more bars.",
                Array.Empty<PreviewSegmentType>()),
            new PreviewSettingFeedback(
                PreviewSettingKey.RequestedLimits,
                PreviewSettingEffectKind.NonGeometric,
                true,
                $"Optional search budgets cannot exceed server ceilings ({serverLimits.MaximumCandidateEvaluations.ToString(CultureInfo.InvariantCulture)} evaluations, {serverLimits.MaximumExecutionTime.ToString("c", CultureInfo.InvariantCulture)}). Limits control cooperative search stops, not geometry or optimality proof.",
                Array.Empty<PreviewSegmentType>())
        };

        return Array.AsReadOnly(feedback);
    }

    private static IReadOnlyList<PreviewSettingFeedback> BuildSettingFeedback(
        CuttingSettings settings,
        EffectiveExecutionLimits effectiveLimits,
        ServerLimits serverLimits)
    {
        var boundaryApplicable = settings.KerfAccountingMode == KerfAccountingMode.ActualCut;
        var boundarySummary = boundaryApplicable
            ? settings.BoundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd
                ? "Allows blade overhang past the stock end for non-exact actual cuts, charging only removed stock material."
                : "Requires the piece plus full blade width to fit for every non-exact actual cut."
            : "Applies only to ActualCut accounting. ConservativePerPiece always reserves full kerf and rejects AllowPartialKerfAtStockEnd.";

        var feedback = new[]
        {
            new PreviewSettingFeedback(
                PreviewSettingKey.Unit,
                PreviewSettingEffectKind.NonGeometric,
                true,
                $"Formats displayed lengths in {settings.Unit!.Symbol} without changing exact internal physical values (1,600 internal units = 1 mm).",
                Array.AsReadOnly(new[] { PreviewSegmentType.Piece, PreviewSegmentType.StartTrim, PreviewSegmentType.EndTrim, PreviewSegmentType.Kerf, PreviewSegmentType.ReusableRemnant, PreviewSegmentType.Scrap })),
            new PreviewSettingFeedback(
                PreviewSettingKey.StockLength,
                PreviewSettingEffectKind.Geometric,
                true,
                "Sets the original bar length before trims are deducted and controls whether sample pieces fit.",
                Array.AsReadOnly(new[] { PreviewSegmentType.StartTrim, PreviewSegmentType.Piece, PreviewSegmentType.ReusableRemnant, PreviewSegmentType.Scrap, PreviewSegmentType.EndTrim })),
            new PreviewSettingFeedback(
                PreviewSettingKey.BladeWidth,
                PreviewSettingEffectKind.Geometric,
                true,
                "Sets the configured blade width for separating cuts. Zero kerf remains valid and still represents a separating cut between non-exact pieces.",
                Array.AsReadOnly(new[] { PreviewSegmentType.Kerf, PreviewSegmentType.BladeOverhang })),
            new PreviewSettingFeedback(
                PreviewSettingKey.KerfAccountingMode,
                PreviewSettingEffectKind.Geometric,
                true,
                settings.KerfAccountingMode == KerfAccountingMode.ActualCut
                    ? "ActualCut exempts an exact fit from additional kerf; non-exact cuts follow the configured boundary policy."
                    : "ConservativePerPiece always requires piece length plus full blade width, even when the piece equals the remaining length.",
                Array.AsReadOnly(new[] { PreviewSegmentType.Kerf, PreviewSegmentType.BladeOverhang })),
            new PreviewSettingFeedback(
                PreviewSettingKey.ActualCutBoundaryPolicy,
                PreviewSettingEffectKind.Geometric,
                boundaryApplicable,
                boundarySummary,
                Array.AsReadOnly(new[] { PreviewSegmentType.Kerf, PreviewSegmentType.BladeOverhang })),
            new PreviewSettingFeedback(
                PreviewSettingKey.StartTrim,
                PreviewSettingEffectKind.Geometric,
                true,
                "Deducts the start allowance before allocating pieces; this allowance already includes its trimming kerf.",
                Array.AsReadOnly(new[] { PreviewSegmentType.StartTrim })),
            new PreviewSettingFeedback(
                PreviewSettingKey.EndTrim,
                PreviewSettingEffectKind.Geometric,
                true,
                "Deducts the end allowance before allocating pieces; this allowance already includes its trimming kerf.",
                Array.AsReadOnly(new[] { PreviewSegmentType.EndTrim })),
            new PreviewSettingFeedback(
                PreviewSettingKey.MinReusableRemnant,
                PreviewSettingEffectKind.Classification,
                true,
                "Classifies a positive final remainder at or above this threshold as reusable remnant; shorter positive remainders are scrap, and zero is neither.",
                Array.AsReadOnly(new[] { PreviewSegmentType.ReusableRemnant, PreviewSegmentType.Scrap })),
            new PreviewSettingFeedback(
                PreviewSettingKey.Objective,
                PreviewSettingEffectKind.NonGeometric,
                true,
                settings.Objective == OptimizationObjective.BarsThenWaste
                    ? "Stock-first ranks fewer used bars ahead of less discarded material (heuristic goal, not a geometric bar change)."
                    : "Waste-first ranks less discarded material ahead of fewer used bars and may intentionally use more bars (heuristic goal, not a geometric bar change).",
                Array.Empty<PreviewSegmentType>()),
            new PreviewSettingFeedback(
                PreviewSettingKey.RequestedLimits,
                PreviewSettingEffectKind.NonGeometric,
                true,
                $"Effective budgets are {effectiveLimits.CandidateEvaluations.ToString(CultureInfo.InvariantCulture)} evaluations and {effectiveLimits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture)} (server ceilings: {serverLimits.MaximumCandidateEvaluations.ToString(CultureInfo.InvariantCulture)} evaluations, {serverLimits.MaximumExecutionTime.ToString("c", CultureInfo.InvariantCulture)}). Limits control cooperative search stops, not geometry or optimality proof.",
                Array.Empty<PreviewSegmentType>())
        };

        return Array.AsReadOnly(feedback);
    }

    private static PreviewObjectiveWorkedComparison BuildObjectiveWorkedComparison()
    {
        var mm = LengthUnit.Millimeter;
        var stock = LengthOperations.Parse("100", mm, allowZero: false);
        var zero = LengthOperations.Parse("0", mm, allowZero: true);
        var threshold = LengthOperations.Parse("10", mm, allowZero: true);
        var piece60 = LengthOperations.Parse("60", mm, allowZero: false);
        var piece35 = LengthOperations.Parse("35", mm, allowZero: false);
        var demand = new[]
        {
            new RequiredPiece("P1", piece60, 1),
            new RequiredPiece("P2", piece35, 1)
        };

        var barsFirstWinner = RankObjectiveExampleLabel(
            new CuttingSettings(mm, stock, zero, KerfAccountingMode.ActualCut, threshold, zero, zero, ActualCutBoundaryPolicy.RequireFullKerf, OptimizationObjective.BarsThenWaste),
            demand,
            out var oneBarSummary,
            out var twoBarSummary);
        var wasteFirstWinner = RankObjectiveExampleLabel(
            new CuttingSettings(mm, stock, zero, KerfAccountingMode.ActualCut, threshold, zero, zero, ActualCutBoundaryPolicy.RequireFullKerf, OptimizationObjective.WasteThenBars),
            demand,
            out _,
            out _);

        return new PreviewObjectiveWorkedComparison(
            IsIllustrative: true,
            IsComputedOptimum: false,
            mm,
            stock,
            zero,
            threshold,
            Array.AsReadOnly(new[] { piece60, piece35 }),
            Array.AsReadOnly(new[] { oneBarSummary, twoBarSummary }),
            barsFirstWinner,
            wasteFirstWinner,
            "Illustrative mm example (not computed for your job): on 100 mm stock with 0 mm kerf/trims and a 10 mm reusable threshold, [60, 35] on one bar discards 5 mm, while two bars discard 0 mm with 40 mm and 65 mm reusable remnants.");
    }

    private static string RankObjectiveExampleLabel(
        CuttingSettings settings,
        IReadOnlyList<RequiredPiece> demand,
        out PreviewObjectiveCandidateSummary oneBarSummary,
        out PreviewObjectiveCandidateSummary twoBarSummary)
    {
        var problem = CuttingProblemFactory.Create("ExampleMaterial", "ExampleProfile", settings, demand).Value!;

        var oneBarCandidate = CuttingPlanCandidate.FromProblem(
            problem,
            [
                new CandidateBar(
                [
                    new CandidatePlacement("P1", 0, demand[0].Length),
                    new CandidatePlacement("P2", 0, demand[1].Length)
                ])
            ],
            "PreviewExample",
            "1",
            SolverTerminationReason.Completed,
            isComplete: true,
            optimalityProven: false);
        var twoBarCandidate = CuttingPlanCandidate.FromProblem(
            problem,
            [
                new CandidateBar([new CandidatePlacement("P1", 0, demand[0].Length)]),
                new CandidateBar([new CandidatePlacement("P2", 0, demand[1].Length)])
            ],
            "PreviewExample",
            "1",
            SolverTerminationReason.Completed,
            isComplete: true,
            optimalityProven: false);

        var oneBarPlan = CuttingPlanValidator.Validate(problem, oneBarCandidate).Value!;
        var twoBarPlan = CuttingPlanValidator.Validate(problem, twoBarCandidate).Value!;
        var best = CuttingPlanScoring.SelectBest([oneBarPlan, twoBarPlan]);

        const string oneBarLabel = "One bar (1 bar, 5 mm discarded)";
        const string twoBarLabel = "Two bars (2 bars, 0 mm discarded, 40 mm and 65 mm reusable)";

        oneBarSummary = new PreviewObjectiveCandidateSummary(
            oneBarLabel,
            oneBarPlan.Totals.UsedBarCount,
            LengthOperations.FromInternalUnits(oneBarPlan.Totals.TotalDiscardedInternalUnits, settings.Unit!, allowZero: true),
            Array.Empty<Length>());

        var twoBarRemnants = twoBarPlan.Bars
            .Select(static b => b.Accounting.ReusableRemnantLength)
            .Where(static r => r.InternalValue > 0)
            .ToArray();
        twoBarSummary = new PreviewObjectiveCandidateSummary(
            twoBarLabel,
            twoBarPlan.Totals.UsedBarCount,
            LengthOperations.FromInternalUnits(twoBarPlan.Totals.TotalDiscardedInternalUnits, settings.Unit!, allowZero: true),
            Array.AsReadOnly(twoBarRemnants));

        return ReferenceEquals(best, oneBarPlan) ? oneBarLabel : twoBarLabel;
    }

    private static PreviewBoundaryPolicyExample BuildBoundaryPolicyExample()
    {
        var mm = LengthUnit.Millimeter;
        var stock = LengthOperations.Parse("100", mm, allowZero: false);
        var blade = LengthOperations.Parse("3", mm, allowZero: true);
        var piece = LengthOperations.Parse("99", mm, allowZero: false);
        var zero = LengthOperations.Parse("0", mm, allowZero: true);

        var cases = new[]
        {
            EvaluateBoundaryCase(
                new CuttingSettings(mm, stock, blade, KerfAccountingMode.ActualCut, zero, zero, zero, ActualCutBoundaryPolicy.RequireFullKerf),
                piece,
                "Actual-cut with RequireFullKerf rejects 99 mm on 100 mm with a 3 mm blade because full kerf cannot fit."),
            EvaluateBoundaryCase(
                new CuttingSettings(mm, stock, blade, KerfAccountingMode.ActualCut, zero, zero, zero, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd),
                piece,
                "Actual-cut with AllowPartialKerfAtStockEnd accepts 99 mm, charging 1 mm kerf and allowing 2 mm blade overhang."),
            EvaluateBoundaryCase(
                new CuttingSettings(mm, stock, blade, KerfAccountingMode.ConservativePerPiece, zero, zero, zero, ActualCutBoundaryPolicy.RequireFullKerf),
                piece,
                "ConservativePerPiece with RequireFullKerf rejects 99 mm because piece plus full 3 mm kerf exceeds 100 mm.")
        };

        return new PreviewBoundaryPolicyExample(
            IsIllustrative: true,
            mm,
            stock,
            blade,
            piece,
            Array.AsReadOnly(cases),
            "Illustrative mm example (not configuration defaults): compares a 99 mm piece on 100 mm stock with a 3 mm blade across valid accounting and boundary policies.");
    }

    private static PreviewBoundaryPolicyCase EvaluateBoundaryCase(
        CuttingSettings settings,
        Length piece,
        string explanation)
    {
        var evaluation = CuttingBar.EvaluateFreshBar(settings, piece).Value!;
        if (!evaluation.IsFeasible)
        {
            return new PreviewBoundaryPolicyCase(
                settings.KerfAccountingMode,
                settings.BoundaryPolicy,
                false,
                null,
                null,
                null,
                evaluation.FailureReason,
                explanation);
        }

        var kerf = evaluation.AccountedKerf!.Value;
        var overhangInternal = settings.KerfAccountingMode == KerfAccountingMode.ActualCut &&
                               settings.BoundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd
            ? checked(settings.BladeWidth.InternalValue - kerf.InternalValue)
            : 0;
        var overhang = LengthOperations.FromInternalUnits(overhangInternal, settings.Unit!, allowZero: true);

        return new PreviewBoundaryPolicyCase(
            settings.KerfAccountingMode,
            settings.BoundaryPolicy,
            true,
            kerf,
            overhang,
            evaluation.ResultingBar!.RemainingLength,
            null,
            explanation);
    }

    private static string BuildTextSummary(
        string sampleLabel,
        PreviewEvaluationStatus status,
        CuttingSettings settings,
        LengthUnit unit,
        PreviewBarSummary bar,
        IReadOnlyList<PreviewPlacementOutcome> placements)
    {
        var placedCount = placements.Count(static p => p.Status == PreviewPlacementStatus.Placed);
        var u = unit.Symbol;
        var statusText = status == PreviewEvaluationStatus.Feasible ? "feasible" : "infeasible";
        var remainderText = bar.RemainderClassification switch
        {
            PreviewRemainderClassification.ReusableRemnant => $"reusable remnant {Format(bar.ReusableRemnantLength, unit)} {u}",
            PreviewRemainderClassification.Scrap => $"scrap {Format(bar.ScrapLength, unit)} {u}",
            _ => $"remaining {Format(bar.RemainingLength, unit)} {u}"
        };

        return $"{sampleLabel} ({statusText}, not an optimization result): {placedCount} of {placements.Count} sample pieces placed sequentially on one {Format(bar.StockLength, unit)} {u} bar " +
               $"(start trim {Format(bar.StartTrim, unit)} {u}, end trim {Format(bar.EndTrim, unit)} {u}, usable {Format(bar.UsableLength, unit)} {u}, " +
               $"pieces {Format(bar.PiecesLength, unit)} {u}, accounted kerf {Format(bar.AccountedKerf, unit)} {u} with {Format(settings.BladeWidth, unit)} {u} blade, " +
               $"{remainderText}, discarded {Format(bar.DiscardedLength, unit)} {u}).";
    }

    private static string Format(Length length, LengthUnit unit)
    {
        return LengthOperations.Format(LengthOperations.WithDisplayUnit(length, unit));
    }

    private sealed record SequentialEvaluationOutcome(
        CuttingBar FinalBar,
        PreviewEvaluationStatus Status,
        List<PreviewPlacementOutcome> Placements,
        List<PreviewBarSegment> Segments,
        List<ValidationError> Errors);
}
