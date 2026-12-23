using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public class SettingsDraftControllerTests
{
    [Fact]
    public void Initial_draft_has_only_approved_defaults_and_blank_required_fields()
    {
        var controller = new SettingsDraftController();
        var snapshot = controller.Current;

        Assert.Equal(0, snapshot.InputRevision);
        Assert.False(snapshot.IsValid);
        Assert.Null(snapshot.ValidatedDraft);
        Assert.Null(snapshot.ActiveSetting);

        Assert.Equal(string.Empty, snapshot.Values.Unit);
        Assert.Equal(string.Empty, snapshot.Values.StockLength);
        Assert.Equal(string.Empty, snapshot.Values.BladeWidth);
        Assert.Equal(string.Empty, snapshot.Values.KerfAccountingMode);
        Assert.Equal(string.Empty, snapshot.Values.MinReusableRemnant);
        Assert.Equal(string.Empty, snapshot.Values.RequestedCandidateEvaluations);
        Assert.Equal(string.Empty, snapshot.Values.RequestedExecutionTime);

        Assert.Equal("0", snapshot.Values.StartTrim);
        Assert.Equal("0", snapshot.Values.EndTrim);
        Assert.Equal(nameof(ActualCutBoundaryPolicy.RequireFullKerf), snapshot.Values.ActualCutBoundaryPolicy);
        Assert.Equal(nameof(OptimizationObjective.BarsThenWaste), snapshot.Values.Objective);

        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.Unit));
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.StockLength));
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.BladeWidth));
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.KerfAccountingMode));
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.MinReusableRemnant));
        Assert.False(snapshot.HasError(SettingsDraftFieldPaths.StartTrim));
        Assert.False(snapshot.HasError(SettingsDraftFieldPaths.EndTrim));
        Assert.False(snapshot.HasError(SettingsDraftFieldPaths.ActualCutBoundaryPolicy));
        Assert.False(snapshot.HasError(SettingsDraftFieldPaths.Objective));
    }

    [Fact]
    public void Completing_required_fields_produces_valid_draft_using_server_ceilings()
    {
        var customLimits = new ServerLimits(
            new DemandLimits(250, 2_000),
            maximumCandidateEvaluations: 50_000,
            maximumExecutionTime: TimeSpan.FromSeconds(4));
        var controller = new SettingsDraftController(customLimits);

        controller.SetUnit("mm");
        controller.SetStockLength("120");
        controller.SetBladeWidth("3");
        controller.SetKerfAccountingMode(nameof(KerfAccountingMode.ActualCut));
        controller.SetMinReusableRemnant("10");

        Assert.True(controller.IsValid);
        Assert.NotNull(controller.ValidatedDraft);
        var valid = controller.ValidatedDraft;
        Assert.Equal(LengthUnit.Millimeter, valid.Unit);
        Assert.Equal(120 * 1_600L, valid.Settings.StockLength.InternalValue);
        Assert.Equal(3 * 1_600L, valid.Settings.BladeWidth.InternalValue);
        Assert.Equal(10 * 1_600L, valid.Settings.MinimumReusableLength.InternalValue);
        Assert.Equal(0, valid.Settings.StartTrim.InternalValue);
        Assert.Equal(0, valid.Settings.EndTrim.InternalValue);
        Assert.Equal(120 * 1_600L, valid.UsableLength.InternalValue);
        Assert.Equal(KerfAccountingMode.ActualCut, valid.Settings.KerfAccountingMode);
        Assert.Equal(ActualCutBoundaryPolicy.RequireFullKerf, valid.Settings.BoundaryPolicy);
        Assert.Equal(OptimizationObjective.BarsThenWaste, valid.Settings.Objective);
        Assert.Null(valid.RequestedLimits);
        Assert.Equal(50_000, valid.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(4), valid.EffectiveLimits.ExecutionTime);
    }

    [Fact]
    public void Zero_blade_width_and_zero_remnant_are_valid_while_zero_stock_is_rejected()
    {
        var controller = CreateValidController();

        controller.SetBladeWidth("0");
        controller.SetMinReusableRemnant("0");
        Assert.True(controller.IsValid);
        Assert.Equal(0, controller.ValidatedDraft!.Settings.BladeWidth.InternalValue);
        Assert.Equal(0, controller.ValidatedDraft!.Settings.MinimumReusableLength.InternalValue);

        controller.SetStockLength("0");
        Assert.False(controller.IsValid);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.StockLength));
    }

    [Theory]
    [InlineData("0.001")]
    [InlineData("1.0000000")]
    [InlineData("-10")]
    [InlineData("+10")]
    [InlineData(" 10")]
    [InlineData("10mm")]
    [InlineData("1,000")]
    [InlineData("1e3")]
    [InlineData("10.")]
    [InlineData(".5")]
    [InlineData("abc")]
    [InlineData("10000001")]
    public void Invalid_precision_syntax_range_and_overflow_values_are_rejected_without_rounding(string invalid)
    {
        var controller = CreateValidController();

        var snapshot = controller.SetStockLength(invalid);

        Assert.False(snapshot.IsValid);
        Assert.Null(snapshot.ValidatedDraft);
        Assert.Equal(invalid, snapshot.Values.StockLength);
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.StockLength));
    }

    [Fact]
    public void Conservative_with_partial_kerf_is_rejected_without_silent_reset()
    {
        var controller = CreateValidController();

        controller.SetActualCutBoundaryPolicy(nameof(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd));
        Assert.True(controller.IsValid);

        var snapshot = controller.SetKerfAccountingMode(nameof(KerfAccountingMode.ConservativePerPiece));
        Assert.False(snapshot.IsValid);
        Assert.Null(snapshot.ValidatedDraft);
        Assert.Equal(
            nameof(KerfAccountingMode.ConservativePerPiece),
            snapshot.Values.KerfAccountingMode);
        Assert.Equal(
            nameof(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd),
            snapshot.Values.ActualCutBoundaryPolicy);
        Assert.Contains(
            "incompatible",
            snapshot.GetFieldError(SettingsDraftFieldPaths.ActualCutBoundaryPolicy),
            StringComparison.OrdinalIgnoreCase);

        // Switching back resolves the conflict cleanly without having lost the policy choice.
        var recovered = controller.SetKerfAccountingMode(nameof(KerfAccountingMode.ActualCut));
        Assert.True(recovered.IsValid);
        Assert.Equal(
            ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            recovered.ValidatedDraft!.Settings.BoundaryPolicy);
    }

    [Fact]
    public void Conservative_with_partial_kerf_conflict_is_reported_even_when_other_fields_are_blank()
    {
        var controller = new SettingsDraftController();
        controller.SetKerfAccountingMode(nameof(KerfAccountingMode.ConservativePerPiece));
        var snapshot = controller.SetActualCutBoundaryPolicy(nameof(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd));

        Assert.False(snapshot.IsValid);
        Assert.Contains(
            "incompatible",
            snapshot.GetFieldError(SettingsDraftFieldPaths.ActualCutBoundaryPolicy),
            StringComparison.OrdinalIgnoreCase);
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.StockLength));
    }

    [Fact]
    public void Combined_trims_boundary_matches_domain_rules()
    {
        var controller = CreateValidController(stockLength: "120");

        controller.SetStartTrim("60");
        controller.SetEndTrim("60");
        Assert.True(controller.IsValid);
        Assert.Equal(0, controller.ValidatedDraft!.UsableLength.InternalValue);

        controller.SetEndTrim("60.000625");
        Assert.False(controller.IsValid);
        Assert.Single(controller.Current.CrossFieldErrors);
        Assert.Contains(
            "trims",
            controller.Current.CrossFieldErrors[0].Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Switching_units_preserves_exact_internal_values()
    {
        var controller = CreateValidController(
            unit: "mm",
            stockLength: "10000000",
            bladeWidth: "0.000625",
            minReusableRemnant: "12.5",
            startTrim: "5.25",
            endTrim: "0");

        var initialStock = controller.ValidatedDraft!.Settings.StockLength.InternalValue;
        var initialBlade = controller.ValidatedDraft!.Settings.BladeWidth.InternalValue;
        var initialRemnant = controller.ValidatedDraft!.Settings.MinimumReusableLength.InternalValue;
        var initialStart = controller.ValidatedDraft!.Settings.StartTrim.InternalValue;
        var initialEnd = controller.ValidatedDraft!.Settings.EndTrim.InternalValue;

        Assert.Equal(LengthOperations.MaxInternalUnits, initialStock);
        Assert.Equal(1, initialBlade);

        controller.SetUnit("cm");
        Assert.True(controller.IsValid);
        Assert.Equal("1000000", controller.Current.Values.StockLength);
        Assert.Equal("0.0000625", controller.Current.Values.BladeWidth);
        Assert.Equal("1.25", controller.Current.Values.MinReusableRemnant);
        Assert.Equal("0.525", controller.Current.Values.StartTrim);
        Assert.Equal("0", controller.Current.Values.EndTrim);
        Assert.Equal(initialStock, controller.ValidatedDraft!.Settings.StockLength.InternalValue);
        Assert.Equal(initialBlade, controller.ValidatedDraft!.Settings.BladeWidth.InternalValue);

        controller.SetUnit("m");
        Assert.True(controller.IsValid);
        Assert.Equal("10000", controller.Current.Values.StockLength);
        Assert.Equal("0.000000625", controller.Current.Values.BladeWidth);
        Assert.Equal("0.0125", controller.Current.Values.MinReusableRemnant);
        Assert.Equal("0.00525", controller.Current.Values.StartTrim);
        Assert.Equal("0", controller.Current.Values.EndTrim);
        Assert.Equal(initialStock, controller.ValidatedDraft!.Settings.StockLength.InternalValue);
        Assert.Equal(initialBlade, controller.ValidatedDraft!.Settings.BladeWidth.InternalValue);
        Assert.Equal(initialRemnant, controller.ValidatedDraft!.Settings.MinimumReusableLength.InternalValue);
        Assert.Equal(initialStart, controller.ValidatedDraft!.Settings.StartTrim.InternalValue);
        Assert.Equal(initialEnd, controller.ValidatedDraft!.Settings.EndTrim.InternalValue);

        controller.SetUnit("mm");
        Assert.True(controller.IsValid);
        Assert.Equal("10000000", controller.Current.Values.StockLength);
        Assert.Equal("0.000625", controller.Current.Values.BladeWidth);
        Assert.Equal("12.5", controller.Current.Values.MinReusableRemnant);
        Assert.Equal("5.25", controller.Current.Values.StartTrim);
        Assert.Equal("0", controller.Current.Values.EndTrim);
    }

    [Fact]
    public void Switching_units_preserves_unparseable_raw_text_and_revalidates()
    {
        var controller = CreateValidController(unit: "mm", stockLength: "2400", bladeWidth: "0.0001");
        Assert.False(controller.IsValid);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.BladeWidth));

        // 0.0001 is off-grid in both mm (0.16) and cm (1.6); switching to cm preserves raw text and converts valid fields.
        controller.SetUnit("cm");
        Assert.False(controller.IsValid);
        Assert.Equal("240", controller.Current.Values.StockLength);
        Assert.Equal("0.0001", controller.Current.Values.BladeWidth);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.BladeWidth));

        // Re-validation under m succeeds because 0.0001 m = 0.1 mm = 160 internal units (on-grid).
        controller.SetUnit("m");
        Assert.True(controller.IsValid);
        Assert.Equal("2.4", controller.Current.Values.StockLength);
        Assert.Equal("0.0001", controller.Current.Values.BladeWidth);
        Assert.Equal(160, controller.ValidatedDraft!.Settings.BladeWidth.InternalValue);

        // Non-numeric raw text stays preserved and invalid across unit switches; user input is never cleared or rounded.
        controller.SetStockLength("not-a-number");
        controller.SetUnit("mm");
        Assert.False(controller.IsValid);
        Assert.Equal("not-a-number", controller.Current.Values.StockLength);
        Assert.Equal("0.1", controller.Current.Values.BladeWidth);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.StockLength));
    }

    [Fact]
    public void Switching_unit_to_blank_preserves_raw_values_and_reports_unit_required()
    {
        var controller = CreateValidController(unit: "mm", stockLength: "2400");

        var snapshot = controller.SetUnit(string.Empty);

        Assert.False(snapshot.IsValid);
        Assert.Equal("2400", snapshot.Values.StockLength);
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.Unit));
        Assert.False(snapshot.HasError(SettingsDraftFieldPaths.StockLength));
    }

    [Fact]
    public void Switching_unit_through_blank_or_invalid_preserves_source_unit_for_lossless_conversion()
    {
        var controller = CreateValidController(
            unit: "mm",
            stockLength: "100",
            bladeWidth: "3",
            minReusableRemnant: "10",
            startTrim: "5",
            endTrim: "2.5");

        var originalStock = controller.ValidatedDraft!.Settings.StockLength.InternalValue;
        var originalBlade = controller.ValidatedDraft!.Settings.BladeWidth.InternalValue;
        var originalRemnant = controller.ValidatedDraft!.Settings.MinimumReusableLength.InternalValue;
        var originalStart = controller.ValidatedDraft!.Settings.StartTrim.InternalValue;
        var originalEnd = controller.ValidatedDraft!.Settings.EndTrim.InternalValue;

        var cleared = controller.SetUnit(string.Empty);
        Assert.False(cleared.IsValid);
        Assert.Equal("100", cleared.Values.StockLength);

        var switchedToCm = controller.SetUnit("cm");
        Assert.True(switchedToCm.IsValid);
        Assert.Equal("10", switchedToCm.Values.StockLength);
        Assert.Equal("0.3", switchedToCm.Values.BladeWidth);
        Assert.Equal("1", switchedToCm.Values.MinReusableRemnant);
        Assert.Equal("0.5", switchedToCm.Values.StartTrim);
        Assert.Equal("0.25", switchedToCm.Values.EndTrim);
        Assert.Equal(originalStock, switchedToCm.ValidatedDraft!.Settings.StockLength.InternalValue);
        Assert.Equal(originalBlade, switchedToCm.ValidatedDraft!.Settings.BladeWidth.InternalValue);
        Assert.Equal(originalRemnant, switchedToCm.ValidatedDraft!.Settings.MinimumReusableLength.InternalValue);
        Assert.Equal(originalStart, switchedToCm.ValidatedDraft!.Settings.StartTrim.InternalValue);
        Assert.Equal(originalEnd, switchedToCm.ValidatedDraft!.Settings.EndTrim.InternalValue);

        // Also holds across an invalid unit value.
        controller.SetUnit("in");
        var switchedToM = controller.SetUnit("m");
        Assert.True(switchedToM.IsValid);
        Assert.Equal("0.1", switchedToM.Values.StockLength);
        Assert.Equal("0.003", switchedToM.Values.BladeWidth);
        Assert.Equal(originalStock, switchedToM.ValidatedDraft!.Settings.StockLength.InternalValue);

        // Returning to the same unit through blank preserves raw trailing-zero text verbatim.
        controller.SetStockLength("0.10");
        controller.SetUnit(string.Empty);
        var returnedToM = controller.SetUnit("m");
        Assert.True(returnedToM.IsValid);
        Assert.Equal("0.10", returnedToM.Values.StockLength);
        Assert.Equal(originalStock, returnedToM.ValidatedDraft!.Settings.StockLength.InternalValue);
    }

    [Fact]
    public void Editing_length_while_unit_is_blank_does_not_apply_stale_source_unit()
    {
        var controller = CreateValidController(
            unit: "mm",
            stockLength: "100",
            bladeWidth: "3",
            minReusableRemnant: "10",
            startTrim: "5",
            endTrim: "2.5");

        controller.SetUnit(string.Empty);
        controller.SetStockLength("50");

        var switchedToCm = controller.SetUnit("cm");
        Assert.True(switchedToCm.IsValid);
        // Edited while unit was blank -> interpreted in the newly selected unit (cm).
        Assert.Equal("50", switchedToCm.Values.StockLength);
        Assert.Equal(50 * 16_000L, switchedToCm.ValidatedDraft!.Settings.StockLength.InternalValue);
        // Untouched fields still remembered mm -> converted losslessly to cm.
        Assert.Equal("0.3", switchedToCm.Values.BladeWidth);
        Assert.Equal("1", switchedToCm.Values.MinReusableRemnant);
        Assert.Equal("0.5", switchedToCm.Values.StartTrim);
        Assert.Equal("0.25", switchedToCm.Values.EndTrim);
    }

    [Fact]
    public void Reset_and_apply_draft_clear_previous_source_unit_tracking()
    {
        var controller = CreateValidController(unit: "mm", stockLength: "100");
        controller.Reset();

        // After Reset, entering values under cm must not inherit pre-reset mm.
        controller.SetStockLength("100");
        controller.SetBladeWidth("3");
        controller.SetKerfAccountingMode(nameof(KerfAccountingMode.ActualCut));
        controller.SetMinReusableRemnant("10");
        var afterResetCm = controller.SetUnit("cm");
        Assert.True(afterResetCm.IsValid);
        Assert.Equal("100", afterResetCm.Values.StockLength);
        Assert.Equal(100 * 16_000L, afterResetCm.ValidatedDraft!.Settings.StockLength.InternalValue);

        // ApplyDraft with blank unit must not inherit prior cm source unit either.
        controller.ApplyDraft(new SettingsDraftInput
        {
            Unit = string.Empty,
            StockLength = "25",
            BladeWidth = "1",
            KerfAccountingMode = nameof(KerfAccountingMode.ActualCut),
            ActualCutBoundaryPolicy = nameof(ActualCutBoundaryPolicy.RequireFullKerf),
            StartTrim = "0",
            EndTrim = "0",
            MinReusableRemnant = "2",
            Objective = nameof(OptimizationObjective.BarsThenWaste)
        });
        var afterApplyM = controller.SetUnit("m");
        Assert.True(afterApplyM.IsValid);
        Assert.Equal("25", afterApplyM.Values.StockLength);
        Assert.Equal(25 * 1_600_000L, afterApplyM.ValidatedDraft!.Settings.StockLength.InternalValue);
    }

    [Fact]
    public void Requested_limits_validate_strictly_against_server_ceilings_without_clamping()
    {
        var serverLimits = new ServerLimits(
            DemandLimits.Default,
            maximumCandidateEvaluations: 100_000,
            maximumExecutionTime: TimeSpan.FromDays(1) + TimeSpan.FromSeconds(5));
        var controller = CreateValidController(serverLimits: serverLimits);

        // Partial pair is rejected.
        controller.SetRequestedCandidateEvaluations("500");
        Assert.False(controller.IsValid);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.RequestedExecutionTime));

        // Valid pair including optional days prefix accepted.
        controller.SetRequestedExecutionTime("1.00:00:00");
        Assert.True(controller.IsValid);
        Assert.Equal(500, controller.ValidatedDraft!.RequestedLimits!.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromDays(1), controller.ValidatedDraft!.RequestedLimits!.ExecutionTime);

        // Above ceiling is rejected without clamping.
        controller.SetRequestedCandidateEvaluations("100001");
        Assert.False(controller.IsValid);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.RequestedCandidateEvaluations));
        Assert.Equal("100001", controller.Current.Values.RequestedCandidateEvaluations);

        controller.SetRequestedCandidateEvaluations("100000");
        controller.SetRequestedExecutionTime("1.00:00:06");
        Assert.False(controller.IsValid);
        Assert.True(controller.Current.HasError(SettingsDraftFieldPaths.RequestedExecutionTime));
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:01")]
    [InlineData(" 00:00:05")]
    [InlineData("00:00:05 ")]
    [InlineData("0:00:05")]
    [InlineData("00:5:00")]
    [InlineData("00:00:5")]
    [InlineData("00:00:05.12345678")]
    [InlineData("5 seconds")]
    [InlineData("00:60:00")]
    [InlineData("25:00:00")]
    [InlineData("+00:00:05")]
    public void Invalid_execution_time_formats_are_rejected(string invalidTime)
    {
        var controller = CreateValidController();
        controller.SetRequestedCandidateEvaluations("100");

        var snapshot = controller.SetRequestedExecutionTime(invalidTime);

        Assert.False(snapshot.IsValid);
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.RequestedExecutionTime));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+10")]
    [InlineData("1,000")]
    [InlineData("10.5")]
    [InlineData(" 10")]
    [InlineData("99999999999999999999999999")]
    public void Invalid_candidate_evaluation_inputs_are_rejected(string invalidEvaluations)
    {
        var controller = CreateValidController();
        controller.SetRequestedExecutionTime("00:00:05");

        var snapshot = controller.SetRequestedCandidateEvaluations(invalidEvaluations);

        Assert.False(snapshot.IsValid);
        Assert.True(snapshot.HasError(SettingsDraftFieldPaths.RequestedCandidateEvaluations));
    }

    [Fact]
    public void Revision_increments_monotonically_and_events_track_draft_and_focus_changes()
    {
        var controller = new SettingsDraftController();
        var revisions = new List<long>();
        var activeKeys = new List<PreviewSettingKey?>();
        controller.Changed += snapshot =>
        {
            revisions.Add(snapshot.InputRevision);
        };
        controller.ActiveSettingChanged += key =>
        {
            activeKeys.Add(key);
        };

        // No-op setter does not bump revision.
        controller.SetStartTrim("0");
        Assert.Equal(0, controller.InputRevision);
        Assert.Empty(revisions);

        // Focus does not bump input revision.
        controller.SetActiveSetting(PreviewSettingKey.StockLength);
        controller.SetActiveSetting(PreviewSettingKey.StockLength);
        Assert.Equal(0, controller.InputRevision);
        Assert.Equal([PreviewSettingKey.StockLength], activeKeys);

        controller.SetUnit("mm");
        controller.SetStockLength("1000");
        Assert.Equal([1L, 2L], revisions);

        controller.Reset();
        Assert.Equal(3, controller.InputRevision);
        Assert.Null(controller.ActiveSetting);
        Assert.Equal([PreviewSettingKey.StockLength, null], activeKeys);
        Assert.False(controller.IsValid);
    }

    [Fact]
    public void Apply_draft_and_apply_validated_preserve_values_and_surface_invalid_imports()
    {
        var controller = new SettingsDraftController();
        var settings = new CuttingSettings(
            LengthUnit.Centimeter,
            LengthOperations.Parse("250", LengthUnit.Centimeter, allowZero: false),
            LengthOperations.Parse("0.3", LengthUnit.Centimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.Parse("20", LengthUnit.Centimeter, allowZero: true),
            LengthOperations.Parse("1", LengthUnit.Centimeter, allowZero: true),
            LengthOperations.Parse("1.5", LengthUnit.Centimeter, allowZero: true),
            ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            OptimizationObjective.WasteThenBars);
        var limits = new RequestedExecutionLimits(5_000, TimeSpan.FromSeconds(2.5));

        var applied = controller.ApplyValidated(settings, limits);
        Assert.True(applied.IsValid);
        Assert.Equal("cm", applied.Values.Unit);
        Assert.Equal("250", applied.Values.StockLength);
        Assert.Equal("0.3", applied.Values.BladeWidth);
        Assert.Equal("20", applied.Values.MinReusableRemnant);
        Assert.Equal("1", applied.Values.StartTrim);
        Assert.Equal("1.5", applied.Values.EndTrim);
        Assert.Equal("5000", applied.Values.RequestedCandidateEvaluations);
        Assert.Equal("00:00:02.5000000", applied.Values.RequestedExecutionTime);

        var invalidDraft = new SettingsDraftInput
        {
            Unit = "in",
            StockLength = "abc",
            BladeWidth = string.Empty,
            KerfAccountingMode = nameof(KerfAccountingMode.ConservativePerPiece),
            ActualCutBoundaryPolicy = nameof(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd),
            StartTrim = "0",
            EndTrim = "0",
            MinReusableRemnant = "0",
            Objective = "Unknown"
        };

        var invalidApplied = controller.ApplyDraft(invalidDraft);
        Assert.False(invalidApplied.IsValid);
        Assert.Equal("in", invalidApplied.Values.Unit);
        Assert.Equal("abc", invalidApplied.Values.StockLength);
        Assert.True(invalidApplied.HasError(SettingsDraftFieldPaths.Unit));
        Assert.True(invalidApplied.HasError(SettingsDraftFieldPaths.BladeWidth));
        Assert.True(invalidApplied.HasError(SettingsDraftFieldPaths.ActualCutBoundaryPolicy));
        Assert.True(invalidApplied.HasError(SettingsDraftFieldPaths.Objective));
    }

    private static SettingsDraftController CreateValidController(
        string unit = "mm",
        string stockLength = "100",
        string bladeWidth = "3",
        string minReusableRemnant = "10",
        string startTrim = "0",
        string endTrim = "0",
        ServerLimits? serverLimits = null)
    {
        var controller = new SettingsDraftController(serverLimits);
        controller.SetUnit(unit);
        controller.SetStockLength(stockLength);
        controller.SetBladeWidth(bladeWidth);
        controller.SetKerfAccountingMode(nameof(KerfAccountingMode.ActualCut));
        controller.SetMinReusableRemnant(minReusableRemnant);
        controller.SetStartTrim(startTrim);
        controller.SetEndTrim(endTrim);
        return controller;
    }
}
