using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public class PreviewEvaluatorTests
{
    private static readonly LengthUnit Mm = LengthUnit.Millimeter;

    [Fact]
    public void Actual_cut_full_and_partial_100_3_99_match_domain_rules()
    {
        var evaluator = new PreviewEvaluator();
        var fullSettings = CreateSettings(Mm, "100", "3", KerfAccountingMode.ActualCut, "0", boundaryPolicy: ActualCutBoundaryPolicy.RequireFullKerf);
        var partialSettings = CreateSettings(Mm, "100", "3", KerfAccountingMode.ActualCut, "0", boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);
        var demand = new[] { Piece("A", "99", 1, Mm) };

        var fullResult = evaluator.Evaluate(new PreviewEvaluationRequest(1, fullSettings, demand));
        Assert.True(fullResult.IsSuccess);
        var full = fullResult.Value!;
        Assert.True(full.IsIllustrative);
        Assert.False(full.IsOptimizationResult);
        Assert.Equal(1, full.InputRevision);
        Assert.Equal(PreviewEvaluationStatus.Infeasible, full.EvaluationStatus);
        var fullPlacement = Assert.Single(full.Placements);
        Assert.Equal(PreviewPlacementStatus.Infeasible, fullPlacement.Status);
        Assert.Equal(PlacementFailureReason.FullKerfDoesNotFit, fullPlacement.FailureReason);
        Assert.Equal(0, full.Bar.PiecesLength.InternalValue);
        Assert.Equal(0, full.Bar.AccountedKerf.InternalValue);
        Assert.Equal(PreviewRemainderClassification.None, full.Bar.RemainderClassification);
        Assert.True(full.Bar.IsMaterialBalanced);

        var partialResult = evaluator.Evaluate(new PreviewEvaluationRequest(2, partialSettings, demand));
        Assert.True(partialResult.IsSuccess);
        var partial = partialResult.Value!;
        Assert.Equal(2, partial.InputRevision);
        Assert.Equal(PreviewEvaluationStatus.Feasible, partial.EvaluationStatus);
        var partialPlacement = Assert.Single(partial.Placements);
        Assert.Equal(PreviewPlacementStatus.Placed, partialPlacement.Status);
        Assert.Equal(Units("1"), partialPlacement.AccountedKerf!.Value.InternalValue);
        Assert.Equal(Units("2"), partialPlacement.BladeOverhang!.Value.InternalValue);
        Assert.False(partialPlacement.IsExactFit);
        Assert.Equal(Units("3"), partial.Bar.ConfiguredBladeWidth.InternalValue);
        Assert.Equal(Units("1"), partial.Bar.AccountedKerf.InternalValue);
        Assert.Equal(0, partial.Bar.RemainingLength.InternalValue);
        Assert.True(partial.Bar.IsMaterialBalanced);

        var overhang = Assert.Single(partial.Segments, static s => s.SegmentType == PreviewSegmentType.BladeOverhang);
        Assert.True(overhang.IsOverhang);
        Assert.Equal(Units("100"), overhang.StartInternalUnits);
        Assert.Equal(Units("102"), overhang.EndInternalUnits);
        Assert.Equal(Units("2"), overhang.LengthInternalUnits);
        Assert.Equal(Units("3"), overhang.ConfiguredBladeWidth!.Value.InternalValue);
    }

    [Theory]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, "100", true, "0", "0", true)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, "97", true, "3", "0", false)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, "99", false, null, null, false)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, "100", true, "0", "0", true)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, "97", true, "3", "0", false)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, "99", true, "1", "0", false)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, "100", false, null, null, false)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, "97", true, "3", "0", false)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, "99", false, null, null, false)]
    public void Single_piece_fixtures_match_cutting_bar_domain_rules(
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy policy,
        string pieceMm,
        bool expectedFeasible,
        string? expectedKerfMm,
        string? expectedRemainingMm,
        bool expectedExactFit)
    {
        var evaluator = new PreviewEvaluator();
        var settings = CreateSettings(Mm, "100", "3", mode, "0", boundaryPolicy: policy);
        var pieceLength = LengthOperations.Parse(pieceMm, Mm, allowZero: false);

        var domainEval = CuttingBar.EvaluateFreshBar(settings, pieceLength).Value!;
        var previewResult = evaluator.Evaluate(new PreviewEvaluationRequest(
            0,
            settings,
            [new RequiredPiece("P1", pieceLength, 1)]));

        Assert.True(previewResult.IsSuccess);
        var preview = previewResult.Value!;
        Assert.Equal(domainEval.IsFeasible, expectedFeasible);
        Assert.Equal(
            expectedFeasible ? PreviewEvaluationStatus.Feasible : PreviewEvaluationStatus.Infeasible,
            preview.EvaluationStatus);

        var placement = Assert.Single(preview.Placements);
        Assert.Equal(expectedExactFit, placement.IsExactFit);

        if (expectedFeasible)
        {
            Assert.Equal(domainEval.AccountedKerf!.Value.InternalValue, placement.AccountedKerf!.Value.InternalValue);
            Assert.Equal(Units(expectedKerfMm!), placement.AccountedKerf!.Value.InternalValue);
            Assert.Equal(domainEval.ResultingBar!.RemainingLength.InternalValue, preview.Bar.RemainingLength.InternalValue);
            Assert.Equal(Units(expectedRemainingMm!), preview.Bar.RemainingLength.InternalValue);
        }
        else
        {
            Assert.Equal(domainEval.FailureReason, placement.FailureReason);
        }
    }

    [Fact]
    public void Conservative_with_partial_kerf_policy_is_explicitly_rejected()
    {
        var evaluator = new PreviewEvaluator();
        var invalidSettings = CreateSettings(
            Mm,
            "100",
            "3",
            KerfAccountingMode.ConservativePerPiece,
            "0",
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);

        var result = evaluator.Evaluate(new PreviewEvaluationRequest(1, invalidSettings, [Piece("A", "50", 1, Mm)]));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, static e => e.Field == "settings.boundaryPolicy" && e.Reason.Contains("incompatible", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Sequential_48_49_and_trimmed_120_5_5_examples_balance_material()
    {
        var evaluator = new PreviewEvaluator();

        var exactSeqSettings = CreateSettings(Mm, "100", "3", KerfAccountingMode.ActualCut, "0");
        var exactSeq = evaluator.Evaluate(new PreviewEvaluationRequest(
            10,
            exactSeqSettings,
            [Piece("A", "48", 1, Mm), Piece("B", "49", 1, Mm)])).Value!;

        Assert.Equal(PreviewEvaluationStatus.Feasible, exactSeq.EvaluationStatus);
        Assert.Equal(Units("97"), exactSeq.Bar.PiecesLength.InternalValue);
        Assert.Equal(Units("3"), exactSeq.Bar.AccountedKerf.InternalValue);
        Assert.Equal(0, exactSeq.Bar.RemainingLength.InternalValue);
        Assert.True(exactSeq.Bar.IsMaterialBalanced);
        Assert.False(exactSeq.Placements[0].IsExactFit);
        Assert.True(exactSeq.Placements[1].IsExactFit);
        Assert.Single(exactSeq.Segments, static s => s.SegmentType == PreviewSegmentType.Kerf);

        var trimmedSettings = CreateSettings(Mm, "120", "3", KerfAccountingMode.ActualCut, "0", startTrim: "5", endTrim: "5");
        var trimmed = evaluator.Evaluate(new PreviewEvaluationRequest(
            11,
            trimmedSettings,
            [Piece("A", "50", 1, Mm), Piece("B", "54", 1, Mm)])).Value!;

        Assert.Equal(PreviewEvaluationStatus.Feasible, trimmed.EvaluationStatus);
        Assert.Equal(Units("110"), trimmed.Bar.UsableLength.InternalValue);
        Assert.Equal(Units("104"), trimmed.Bar.PiecesLength.InternalValue);
        Assert.Equal(Units("6"), trimmed.Bar.AccountedKerf.InternalValue);
        Assert.Equal(Units("5"), trimmed.Bar.StartTrim.InternalValue);
        Assert.Equal(Units("5"), trimmed.Bar.EndTrim.InternalValue);
        Assert.Equal(Units("120"), trimmed.Bar.AccountedMaterialLength.InternalValue);
        Assert.True(trimmed.Bar.IsMaterialBalanced);
        Assert.Contains(trimmed.Segments, static s => s.SegmentType == PreviewSegmentType.StartTrim && s.StartInternalUnits == 0 && s.EndInternalUnits == 5 * 1_600);
        Assert.Contains(trimmed.Segments, static s => s.SegmentType == PreviewSegmentType.EndTrim && s.StartInternalUnits == 115 * 1_600 && s.EndInternalUnits == 120 * 1_600);
    }

    [Fact]
    public void Zero_kerf_still_emits_separating_cut_and_remnant_threshold_classifies_equality_as_reusable()
    {
        var evaluator = new PreviewEvaluator();

        var reusableEqSettings = CreateSettings(Mm, "100", "0", KerfAccountingMode.ActualCut, "5");
        var reusableEq = evaluator.Evaluate(new PreviewEvaluationRequest(
            1,
            reusableEqSettings,
            [Piece("A", "60", 1, Mm), Piece("B", "35", 1, Mm)])).Value!;

        Assert.Equal(Units("5"), reusableEq.Bar.RemainingLength.InternalValue);
        Assert.Equal(Units("5"), reusableEq.Bar.ReusableRemnantLength.InternalValue);
        Assert.Equal(0, reusableEq.Bar.ScrapLength.InternalValue);
        Assert.Equal(PreviewRemainderClassification.ReusableRemnant, reusableEq.Bar.RemainderClassification);
        Assert.Contains(reusableEq.Segments, static s => s.SegmentType == PreviewSegmentType.Kerf && s.LengthInternalUnits == 0);
        Assert.Contains(reusableEq.Segments, static s => s.SegmentType == PreviewSegmentType.ReusableRemnant && s.LengthInternalUnits == 5 * 1_600);

        var scrapSettings = CreateSettings(Mm, "100", "0", KerfAccountingMode.ActualCut, "6");
        var scrap = evaluator.Evaluate(new PreviewEvaluationRequest(
            2,
            scrapSettings,
            [Piece("A", "60", 1, Mm), Piece("B", "35", 1, Mm)])).Value!;

        Assert.Equal(0, scrap.Bar.ReusableRemnantLength.InternalValue);
        Assert.Equal(Units("5"), scrap.Bar.ScrapLength.InternalValue);
        Assert.Equal(PreviewRemainderClassification.Scrap, scrap.Bar.RemainderClassification);
        Assert.Equal(Units("5"), scrap.Bar.DiscardedLength.InternalValue);
        Assert.Contains(scrap.Segments, static s => s.SegmentType == PreviewSegmentType.Scrap && s.LengthInternalUnits == 5 * 1_600);

        var zeroThresholdSettings = CreateSettings(Mm, "100", "0", KerfAccountingMode.ActualCut, "0");
        var zeroThreshold = evaluator.Evaluate(new PreviewEvaluationRequest(
            3,
            zeroThresholdSettings,
            [Piece("A", "99", 1, Mm)])).Value!;
        Assert.Equal(PreviewRemainderClassification.ReusableRemnant, zeroThreshold.Bar.RemainderClassification);
        Assert.Equal(Units("1"), zeroThreshold.Bar.ReusableRemnantLength.InternalValue);
    }

    [Fact]
    public void Infeasible_middle_piece_marks_remaining_pieces_not_evaluated()
    {
        var evaluator = new PreviewEvaluator();
        var settings = CreateSettings(Mm, "100", "3", KerfAccountingMode.ActualCut, "10");

        var result = evaluator.Evaluate(new PreviewEvaluationRequest(
            5,
            settings,
            [Piece("A", "60", 1, Mm), Piece("B", "50", 1, Mm), Piece("C", "10", 1, Mm)])).Value!;

        Assert.Equal(PreviewEvaluationStatus.Infeasible, result.EvaluationStatus);
        Assert.Equal(3, result.Placements.Count);
        Assert.Equal(PreviewPlacementStatus.Placed, result.Placements[0].Status);
        Assert.Equal(PreviewPlacementStatus.Infeasible, result.Placements[1].Status);
        Assert.Equal(PlacementFailureReason.PieceExceedsRemaining, result.Placements[1].FailureReason);
        Assert.Equal(PreviewPlacementStatus.NotEvaluated, result.Placements[2].Status);
        Assert.Equal(Units("60"), result.Bar.PiecesLength.InternalValue);
        Assert.Equal(Units("3"), result.Bar.AccountedKerf.InternalValue);
        Assert.Equal(Units("37"), result.Bar.RemainingLength.InternalValue);
        Assert.True(result.Bar.IsMaterialBalanced);
    }

    [Fact]
    public void Setting_feedback_and_worked_comparisons_cover_all_ten_settings_and_domain_examples()
    {
        var evaluator = new PreviewEvaluator();
        var conservative = CreateSettings(Mm, "100", "3", KerfAccountingMode.ConservativePerPiece, "10");
        var result = evaluator.Evaluate(new PreviewEvaluationRequest(
            9,
            conservative,
            [Piece("A", "50", 1, Mm)],
            ActiveSetting: PreviewSettingKey.Objective)).Value!;

        Assert.Equal(10, result.SettingFeedback.Count);
        var boundaryFeedback = Assert.Single(result.SettingFeedback, static f => f.SettingKey == PreviewSettingKey.ActualCutBoundaryPolicy);
        Assert.False(boundaryFeedback.IsApplicable);

        var objFeedback = Assert.Single(result.SettingFeedback, static f => f.SettingKey == PreviewSettingKey.Objective);
        Assert.Equal(PreviewSettingEffectKind.NonGeometric, objFeedback.EffectKind);
        var limitsFeedback = Assert.Single(result.SettingFeedback, static f => f.SettingKey == PreviewSettingKey.RequestedLimits);
        Assert.Equal(PreviewSettingEffectKind.NonGeometric, limitsFeedback.EffectKind);

        Assert.True(result.ObjectiveWorkedComparison.IsIllustrative);
        Assert.False(result.ObjectiveWorkedComparison.IsComputedOptimum);
        Assert.Contains("One bar", result.ObjectiveWorkedComparison.BarsThenWastePreferredLabel, StringComparison.Ordinal);
        Assert.Contains("Two bars", result.ObjectiveWorkedComparison.WasteThenBarsPreferredLabel, StringComparison.Ordinal);

        Assert.True(result.BoundaryPolicyExample.IsIllustrative);
        Assert.Equal(3, result.BoundaryPolicyExample.Cases.Count);
        Assert.False(result.BoundaryPolicyExample.Cases[0].IsFeasible);
        Assert.True(result.BoundaryPolicyExample.Cases[1].IsFeasible);
        Assert.Equal(Units("1"), result.BoundaryPolicyExample.Cases[1].AccountedKerf!.Value.InternalValue);
        Assert.Equal(Units("2"), result.BoundaryPolicyExample.Cases[1].BladeOverhang!.Value.InternalValue);
        Assert.False(result.BoundaryPolicyExample.Cases[2].IsFeasible);
    }

    [Fact]
    public void Unit_change_preserves_exact_physical_values_and_sample_bounds_reject_excess_without_expansion()
    {
        var evaluator = new PreviewEvaluator();
        var cm = LengthUnit.Centimeter;
        var mmSettings = CreateSettings(Mm, "100", "3", KerfAccountingMode.ActualCut, "10");
        var cmSettings = CreateSettings(cm, "10", "0.3", KerfAccountingMode.ActualCut, "1");

        var mmEval = evaluator.Evaluate(new PreviewEvaluationRequest(1, mmSettings, [Piece("A", "48", 1, Mm)])).Value!;
        var cmEval = evaluator.Evaluate(new PreviewEvaluationRequest(1, cmSettings, [Piece("A", "4.8", 1, cm)])).Value!;

        Assert.Equal(mmEval.Bar.StockLength.InternalValue, cmEval.Bar.StockLength.InternalValue);
        Assert.Equal(mmEval.Bar.PiecesLength.InternalValue, cmEval.Bar.PiecesLength.InternalValue);
        Assert.Equal(mmEval.Bar.AccountedKerf.InternalValue, cmEval.Bar.AccountedKerf.InternalValue);
        Assert.Equal(mmEval.Bar.RemainingLength.InternalValue, cmEval.Bar.RemainingLength.InternalValue);

        var tooManyRows = Enumerable.Range(1, PreviewLimits.MaxSampleRows + 1)
            .Select(static i => Piece($"L{i}", "1", 1, Mm))
            .ToArray();
        var rowsResult = evaluator.Evaluate(new PreviewEvaluationRequest(1, mmSettings, tooManyRows));
        Assert.False(rowsResult.IsSuccess);
        Assert.Contains(rowsResult.Errors, static e => e.Field == "sampleDemand");

        var tooManyPieces = new[] { Piece("HUGE", "1", long.MaxValue, Mm) };
        var piecesResult = evaluator.Evaluate(new PreviewEvaluationRequest(1, mmSettings, tooManyPieces));
        Assert.False(piecesResult.IsSuccess);
        Assert.Contains(piecesResult.Errors, static e => e.Field == "sampleDemand");

        var stricterServerLimits = new ServerLimits(new DemandLimits(maximumDemandRows: 2, maximumExpandedPieces: 3));
        var strictEvaluator = new PreviewEvaluator(stricterServerLimits);
        var strictResult = strictEvaluator.Evaluate(new PreviewEvaluationRequest(1, mmSettings, [Piece("A", "1", 4, Mm)]));
        Assert.False(strictResult.IsSuccess);
        Assert.Contains(strictResult.Errors, static e => e.Field == "sampleDemand");
    }

    [Fact]
    public void Preview_evaluator_has_no_optimizer_job_usage_or_persistence_dependencies()
    {
        var constructors = typeof(PreviewEvaluator).GetConstructors();
        var ctor = Assert.Single(constructors);
        foreach (var param in ctor.GetParameters())
        {
            var ns = param.ParameterType.Namespace ?? string.Empty;
            Assert.DoesNotContain(".Jobs", ns, StringComparison.Ordinal);
            Assert.DoesNotContain(".Persistence", ns, StringComparison.Ordinal);
            Assert.DoesNotContain(".Infrastructure", ns, StringComparison.Ordinal);
            Assert.DoesNotContain("Optimizer", param.ParameterType.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Usage", param.ParameterType.Name, StringComparison.OrdinalIgnoreCase);
        }

        var previewTypes = typeof(PreviewEvaluator).Assembly.GetTypes()
            .Where(static t => t.Namespace == "CuttingOptimizer.Application.Preview")
            .ToArray();
        Assert.NotEmpty(previewTypes);

        foreach (var type in previewTypes)
        {
            foreach (var field in type.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            {
                var ns = field.FieldType.Namespace ?? string.Empty;
                Assert.DoesNotContain(".Jobs", ns, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Max_stock_length_with_partial_kerf_overhang_succeeds_without_range_overflow()
    {
        var evaluator = new PreviewEvaluator();
        var settings = CreateSettings(Mm, "10000000", "3", KerfAccountingMode.ActualCut, "0", boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);
        var result = evaluator.Evaluate(new PreviewEvaluationRequest(1, settings, [Piece("MAX", "9999999", 1, Mm)]));

        Assert.True(result.IsSuccess);
        var preview = result.Value!;
        Assert.Equal(PreviewEvaluationStatus.Feasible, preview.EvaluationStatus);
        var overhang = Assert.Single(preview.Segments, static s => s.SegmentType == PreviewSegmentType.BladeOverhang);
        Assert.Equal(16_000_000_000L, overhang.StartInternalUnits);
        Assert.Equal(16_000_003_200L, overhang.EndInternalUnits);
    }

    private static CuttingSettings CreateSettings(
        LengthUnit unit,
        string stock,
        string blade,
        KerfAccountingMode mode,
        string minReusable,
        string startTrim = "0",
        string endTrim = "0",
        ActualCutBoundaryPolicy boundaryPolicy = ActualCutBoundaryPolicy.RequireFullKerf,
        OptimizationObjective objective = OptimizationObjective.BarsThenWaste)
    {
        return new CuttingSettings(
            unit,
            LengthOperations.Parse(stock, unit, allowZero: false),
            LengthOperations.Parse(blade, unit, allowZero: true),
            mode,
            LengthOperations.Parse(minReusable, unit, allowZero: true),
            LengthOperations.Parse(startTrim, unit, allowZero: true),
            LengthOperations.Parse(endTrim, unit, allowZero: true),
            boundaryPolicy,
            objective);
    }

    private static RequiredPiece Piece(string lineId, string length, long quantity, LengthUnit unit)
    {
        return new RequiredPiece(lineId, LengthOperations.Parse(length, unit, allowZero: false), quantity);
    }

    private static long Units(string mm)
    {
        return LengthOperations.Parse(mm, Mm, allowZero: true).InternalValue;
    }
}
