using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public sealed class ManualDemandDraftTests
{
    [Fact]
    public void Exact_metric_parsing_accepts_mm_cm_and_m_and_builds_preflighted_problem()
    {
        var settings = CreateValidatedSettings("6000", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");

        draft.SetMaterial("  Steel  ");
        draft.SetProfile("  Box-40x40  ");
        draft.AddRow("L-1", "1500.25", "3");
        draft.SetDemandUnit("m");

        Assert.True(draft.IsValid);
        Assert.NotNull(draft.Problem);
        Assert.Equal("Steel", draft.Problem!.Material);
        Assert.Equal("Box-40x40", draft.Problem.Profile);
        Assert.Equal("1.50025", draft.Current.Rows[0].Length);
        Assert.Equal(LengthUnit.Millimeter, draft.SettingsDraft!.Unit);
        Assert.Equal(LengthOperations.Parse("1500.25", LengthUnit.Millimeter, allowZero: false).InternalValue,
            draft.Problem.Pieces[0].Length.InternalValue);
        Assert.Equal(3, draft.Current.TotalExpandedPieces);
    }

    [Theory]
    [InlineData("mm", "1.1234567")]
    [InlineData("cm", "1.12345678")]
    [InlineData("m", "1.1234567891")]
    [InlineData("mm", "0.0001")]
    [InlineData("mm", "0")]
    [InlineData("mm", "-10")]
    [InlineData("mm", "1e3")]
    [InlineData("mm", "10000001")]
    public void Precision_zero_format_and_range_violations_are_rejected_without_rounding(string unit, string rawLength)
    {
        var settings = CreateValidatedSettings("6000", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: unit);
        draft.SetMaterial("Steel");
        draft.SetProfile("Tube");
        draft.AddRow("L1", rawLength, "1");

        Assert.False(draft.IsValid);
        Assert.Null(draft.Problem);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(0)));
        Assert.Equal(rawLength, draft.Current.Rows[0].Length);
    }

    [Fact]
    public void Unit_switching_converts_parseable_rows_losslessly_and_preserves_invalid_text_and_source_unit()
    {
        var settings = CreateValidatedSettings("6000", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Flat");
        draft.AddRow("VALID", "1250.5", "1");
        draft.AddRow("BAD", "1.1234567", "1");

        draft.SetDemandUnit("");
        Assert.Equal("1250.5", draft.Current.Rows[0].Length);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.DemandUnit));

        draft.SetDemandUnit("cm");
        Assert.Equal("125.05", draft.Current.Rows[0].Length);
        Assert.Equal("1.1234567", draft.Current.Rows[1].Length);

        draft.SetDemandUnit("m");
        Assert.Equal("1.2505", draft.Current.Rows[0].Length);
        Assert.Equal(LengthUnit.Millimeter, draft.SettingsDraft!.Unit);
    }

    [Fact]
    public void Failed_unit_conversion_preserves_original_source_unit_and_remains_invalid()
    {
        var settings = CreateValidatedSettings("6000", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Flat");
        draft.AddRow("BAD", "1.1234567", "1");
        draft.AddRow("GRID", "1.0000625", "1");

        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(0)));
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(1)));

        draft.SetDemandUnit("");
        draft.SetDemandUnit("cm");

        // Both exceed mm precision (6 digits), so mm source unit is preserved and rows remain invalid
        // instead of silently reinterpreting the raw text as 7-digit cm.
        Assert.Equal("cm", draft.Current.DemandUnit);
        Assert.Equal("1.1234567", draft.Current.Rows[0].Length);
        Assert.Equal("1.0000625", draft.Current.Rows[1].Length);
        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(0)));
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(1)));

        // Re-entering an exact cm value (1.0000625 cm = 16,001 internal units) while demand unit is cm
        // replaces that row's source unit with cm and validates cleanly.
        draft.SetRowLength(0, "10");
        draft.SetRowLength(1, "1.0000625");
        Assert.True(draft.IsValid);
        Assert.Equal(16_001, draft.Problem!.Pieces[1].Length.InternalValue);
    }

    [Fact]
    public void Unchanged_length_edits_with_cleared_or_invalid_unit_preserve_saved_source_unit()
    {
        var settings = CreateValidatedSettings("6000", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Flat");
        draft.AddRow("R1", "5", "1");

        draft.SetDemandUnit("");
        var revisionBeforeSet = draft.InputRevision;
        draft.SetRowLength(0, "5");
        Assert.Equal(revisionBeforeSet, draft.InputRevision);

        draft.UpdateRow(0, "R1-NEW", "5", "2");
        Assert.Equal("R1-NEW", draft.Current.Rows[0].LineId);
        Assert.Equal("2", draft.Current.Rows[0].Quantity);

        draft.SetDemandUnit("in");
        draft.SetRowLength(0, "5");
        draft.UpdateRow(0, "R1-FINAL", "5", "3");

        // Switching to a valid unit must convert the preserved 5 mm row to 0.005 m, not reinterpret it as 5 m.
        draft.SetDemandUnit("m");
        Assert.True(draft.IsValid);
        Assert.Equal("0.005", draft.Current.Rows[0].Length);
        Assert.Equal(LengthOperations.Parse("5", LengthUnit.Millimeter, allowZero: false).InternalValue,
            draft.Problem!.Pieces[0].Length.InternalValue);
    }

    [Fact]
    public void Row_and_expanded_piece_caps_are_enforced_without_silent_truncation()
    {
        var strictLimits = new ServerLimits(new DemandLimits(maximumDemandRows: 2, maximumExpandedPieces: 5));
        var settings = CreateValidatedSettings("100", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, strictLimits);
        var draft = new ManualDemandDraft(strictLimits, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Bar");
        draft.AddRow("L1", "20", "2");
        draft.AddRow("L2", "30", "3");

        Assert.True(draft.IsValid);
        Assert.Equal(5, draft.Current.TotalExpandedPieces);

        draft.SetRowQuantity(1, "4");
        Assert.False(draft.IsValid);
        Assert.Equal(6, draft.Current.TotalExpandedPieces);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowQuantity(1)));

        draft.SetRowQuantity(1, "3");
        draft.AddRow("L3", "10", "1");
        Assert.False(draft.IsValid);
        Assert.Equal(3, draft.Current.Rows.Count);
        Assert.Equal(6, draft.Current.TotalExpandedPieces);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.Demand));
    }

    [Fact]
    public void Extreme_quantities_do_not_overflow_and_report_validation_errors()
    {
        var settings = CreateValidatedSettings("100", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Bar");
        draft.AddRow("L1", "10", long.MaxValue.ToString());
        draft.AddRow("L2", "10", "10");

        Assert.False(draft.IsValid);
        Assert.Equal(long.MaxValue, draft.Current.TotalExpandedPieces);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowQuantity(0)));
        Assert.False(draft.Current.HasError(ManualDemandFieldPaths.RowQuantity(1)));
    }

    [Fact]
    public void Duplicate_line_ids_use_ordinal_comparison_and_reject_invalid_identifiers()
    {
        var settings = CreateValidatedSettings("100", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Bar");
        draft.AddRow("CutA", "20", "1");
        draft.AddRow("cuta", "20", "1");
        Assert.True(draft.IsValid);

        draft.AddRow("CutA", "20", "1");
        Assert.False(draft.IsValid);
        Assert.Contains("ordinal", draft.Current.GetFieldError(ManualDemandFieldPaths.RowLineId(2)), StringComparison.OrdinalIgnoreCase);

        draft.SetRowLineId(2, " CutB ");
        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLineId(2)));
    }

    [Fact]
    public void Material_and_profile_enforce_unicode_name_validator_rules()
    {
        var settings = CreateValidatedSettings("100", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.AddRow("L1", "20", "1");

        draft.SetMaterial("  Сталь-Δ  ");
        draft.SetProfile("  Café-40x40  ");
        Assert.True(draft.IsValid);
        Assert.Equal("Сталь-Δ", draft.Problem!.Material);
        Assert.Equal("Café-40x40", draft.Problem.Profile);

        draft.SetMaterial(new string('é', 129));
        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.Material));

        draft.SetMaterial("bad\uD800surrogate");
        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.Material));
    }

    [Theory]
    [InlineData("99", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, false)]
    [InlineData("99", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, true)]
    [InlineData("100", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, true)]
    [InlineData("100", KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, false)]
    [InlineData("97", KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, true)]
    public void Fresh_bar_preflight_applies_exact_kerf_and_boundary_policy(
        string pieceMm,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary,
        bool expectedValid)
    {
        var settings = CreateValidatedSettings("100", "3", mode, boundary);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Box");
        draft.AddRow("L1", pieceMm, "1");

        Assert.Equal(expectedValid, draft.IsValid);
        if (expectedValid)
        {
            Assert.NotNull(draft.Problem);
            Assert.Empty(draft.Current.Errors);
        }
        else
        {
            Assert.Null(draft.Problem);
            Assert.Contains("kerf", draft.Current.GetFieldError(ManualDemandFieldPaths.RowLength(0)), StringComparison.OrdinalIgnoreCase);
            Assert.Single(draft.Current.GetRowErrors(0));
        }
    }

    [Fact]
    public void Changing_settings_draft_re_runs_fresh_bar_preflight_even_with_independent_demand_unit()
    {
        var fullKerf = CreateValidatedSettings("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var partialKerf = CreateValidatedSettings("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);
        var draft = new ManualDemandDraft(ServerLimits.Default, fullKerf, initialDemandUnit: "m");
        draft.SetMaterial("Steel");
        draft.SetProfile("Box");
        draft.AddRow("L1", "0.099", "1");

        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(0)));

        var revisionBefore = draft.InputRevision;
        draft.SetSettingsDraft(partialKerf);
        Assert.True(draft.IsValid);
        Assert.Equal(revisionBefore + 1, draft.InputRevision);

        draft.SetSettingsDraft(null);
        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.Settings));
    }

    [Fact]
    public void Trims_and_row_mutations_increment_revision_only_on_change_and_preserve_row_ids()
    {
        var trimmed = CreateValidatedSettings("100", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, startTrimMm: "5", endTrimMm: "5");
        var draft = new ManualDemandDraft(ServerLimits.Default, trimmed, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Box");
        draft.AddRow("FIRST", "90", "1");
        draft.AddRow("SECOND", "91", "1");

        var firstId = draft.Current.Rows[0].RowId;
        var secondId = draft.Current.Rows[1].RowId;
        Assert.False(draft.IsValid);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(1)));

        var revisionBeforeNoOp = draft.InputRevision;
        draft.SetMaterial("Steel");
        draft.UpdateRow(0, "FIRST", "90", "1");
        Assert.Equal(revisionBeforeNoOp, draft.InputRevision);

        draft.RemoveRow(0);
        Assert.Single(draft.Current.Rows);
        Assert.NotEqual(firstId, draft.Current.Rows[0].RowId);
        Assert.Equal(secondId, draft.Current.Rows[0].RowId);
        Assert.True(draft.Current.HasError(ManualDemandFieldPaths.RowLength(0)));

        draft.Reset("cm");
        Assert.Empty(draft.Current.Rows);
        Assert.Equal("cm", draft.Current.DemandUnit);
    }

    [Fact]
    public void Replace_rows_is_atomic_when_enumeration_fails_or_contains_null()
    {
        var settings = CreateValidatedSettings("100", "0", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf);
        var draft = new ManualDemandDraft(ServerLimits.Default, settings, initialDemandUnit: "mm");
        draft.SetMaterial("Steel");
        draft.SetProfile("Box");
        draft.AddRow("ORIG", "25", "2");

        var originalRevision = draft.InputRevision;
        var originalRowId = draft.Current.Rows[0].RowId;

        Assert.Throws<ArgumentException>(delegate
        {
            _ = draft.ReplaceRows([new ManualDemandRowInput("A", "10", "1"), null!]);
        });

        Assert.True(draft.IsValid);
        Assert.Equal(originalRevision, draft.InputRevision);
        Assert.Single(draft.Current.Rows);
        Assert.Equal(originalRowId, draft.Current.Rows[0].RowId);
        Assert.Equal("ORIG", draft.Current.Rows[0].LineId);

        Assert.Throws<InvalidOperationException>(delegate
        {
            _ = draft.ReplaceRows(ThrowingRows());
        });

        Assert.True(draft.IsValid);
        Assert.Equal(originalRevision, draft.InputRevision);
        Assert.Single(draft.Current.Rows);
        Assert.Equal(originalRowId, draft.Current.Rows[0].RowId);

        // Next successful AddRow verifies _nextRowId was not leaked by failed ReplaceRows calls.
        draft.AddRow("SECOND", "20", "1");
        Assert.Equal(originalRowId + 1, draft.Current.Rows[1].RowId);
    }

    private static IEnumerable<ManualDemandRowInput> ThrowingRows()
    {
        yield return new ManualDemandRowInput("A", "10", "1");
        throw new InvalidOperationException("Enumeration failed.");
    }

    private static ValidatedSettingsDraft CreateValidatedSettings(
        string stockMm,
        string bladeMm,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary,
        ServerLimits? serverLimits = null,
        string startTrimMm = "0",
        string endTrimMm = "0")
    {
        var controller = new SettingsDraftController(serverLimits);
        controller.SetUnit("mm");
        controller.SetStockLength(stockMm);
        controller.SetBladeWidth(bladeMm);
        controller.SetKerfAccountingMode(mode.ToString());
        controller.SetActualCutBoundaryPolicy(boundary.ToString());
        controller.SetStartTrim(startTrimMm);
        controller.SetEndTrim(endTrimMm);
        controller.SetMinReusableRemnant("10");
        controller.SetObjective(OptimizationObjective.BarsThenWaste.ToString());
        Assert.True(controller.IsValid);
        return controller.ValidatedDraft!;
    }
}
