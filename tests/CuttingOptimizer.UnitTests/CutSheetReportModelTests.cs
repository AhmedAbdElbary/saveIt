using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public class CutSheetReportModelTests
{
    [Fact]
    public void FromCommittedResult_maps_metadata_sorts_demand_ordinally_and_preserves_interrupted_status()
    {
        var jobId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var committedAt = new DateTime(2026, 12, 22, 8, 30, 0, DateTimeKind.Utc);
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Mm("100"),
            Mm("3"),
            KerfAccountingMode.ActualCut,
            Mm("10"),
            startTrim: Mm("2"),
            endTrim: Mm("3"),
            boundaryPolicy: ActualCutBoundaryPolicy.RequireFullKerf,
            objective: OptimizationObjective.WasteThenBars);

        var demand = new RequiredPiece[]
        {
            new("a-1", Mm("20"), 1),
            new("B-2", Mm("30"), 1),
            new("A-1", Mm("25"), 1)
        };

        var problem = CuttingProblemFactory.Create("Steel-ÄÖÜ", "Tube (40x40)", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("B-2", 0, Mm("30")), new("A-1", 0, Mm("25")), new("a-1", 0, Mm("20"))])],
                "DeterministicHeuristic",
                "1.2.3",
                SolverTerminationReason.Completed)).Value!;

        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(5000, TimeSpan.FromSeconds(4))).Value!;
        var committed = new CommittedJobResult(
            jobId,
            JobStatus.Cancelled,
            JobTerminationReason.Cancelled,
            SolverTerminationReason.Completed,
            limits,
            plan,
            committedAt);

        var model = CutSheetReportModel.FromCommittedResult(committed);

        Assert.Equal(CutSheetReportModel.CurrentSchemaVersion, model.SchemaVersion);
        Assert.Equal(jobId, model.JobId);
        Assert.Equal(JobStatus.Cancelled, model.Status);
        Assert.True(model.IsInterrupted);
        Assert.Equal(JobTerminationReason.Cancelled, model.CommittedTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, model.RawSolverTerminationReason);
        Assert.Equal(committedAt, model.CommittedAtUtc);
        Assert.Equal("DeterministicHeuristic", model.AlgorithmName);
        Assert.Equal("1.2.3", model.AlgorithmVersion);
        Assert.False(model.OptimalityProven);
        Assert.Equal("Steel-ÄÖÜ", model.Material);
        Assert.Equal("Tube (40x40)", model.Profile);
        Assert.Equal(LengthUnit.Millimeter, model.Unit);
        Assert.Equal(Mm("95").InternalValue, model.EffectiveSettings.UsableLength.InternalValue);
        Assert.Equal(5000, model.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(4), model.EffectiveLimits.ExecutionTime);

        // Ordinal order: "A-1" (65) < "B-2" (66) < "a-1" (97).
        Assert.Equal(["A-1", "B-2", "a-1"], model.Demand.Select(static r =>
        {
            return r.LineId;
        }).ToArray());
        Assert.Single(model.Bars);
        Assert.Equal(3, model.Bars[0].Placements.Count);
        Assert.Equal(1, model.Totals.UsedBarCount);
        Assert.Equal(3, model.Totals.TotalPieceCount);
    }

    [Fact]
    public void FromCommittedResult_classifies_exact_fit_zero_kerf_and_partial_kerf_overhang()
    {
        var exactSettings = new CuttingSettings(
            LengthUnit.Millimeter,
            Mm("100"),
            Mm("3"),
            KerfAccountingMode.ActualCut,
            Mm("0"),
            boundaryPolicy: ActualCutBoundaryPolicy.RequireFullKerf);
        var exactProblem = CuttingProblemFactory.Create("Steel", "Flat", exactSettings, [new("p1", Mm("100"), 1)]).Value!;
        var exactPlan = CuttingPlanValidator.Validate(
            exactProblem,
            CuttingPlanCandidate.FromProblem(exactProblem, [new([new("p1", 0, Mm("100"))])], "Test", "1.0.0")).Value!;
        var exactModel = CutSheetReportModel.FromCommittedResult(WrapCommitted(exactPlan));

        var exactPlacement = Assert.Single(exactModel.Bars[0].Placements);
        Assert.True(exactPlacement.IsExactFitZeroKerf);
        Assert.False(exactPlacement.IsPartialKerfOverhang);
        Assert.Equal(0, exactPlacement.AccountedKerf.InternalValue);
        Assert.Equal(0, exactPlacement.BladeOverhangLength.InternalValue);

        var partialSettings = new CuttingSettings(
            LengthUnit.Millimeter,
            Mm("100"),
            Mm("3"),
            KerfAccountingMode.ActualCut,
            Mm("0"),
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);
        var partialProblem = CuttingProblemFactory.Create("Steel", "Flat", partialSettings, [new("p1", Mm("99"), 1)]).Value!;
        var partialPlan = CuttingPlanValidator.Validate(
            partialProblem,
            CuttingPlanCandidate.FromProblem(partialProblem, [new([new("p1", 0, Mm("99"))])], "Test", "1.0.0")).Value!;
        var partialModel = CutSheetReportModel.FromCommittedResult(WrapCommitted(partialPlan));

        var partialPlacement = Assert.Single(partialModel.Bars[0].Placements);
        Assert.False(partialPlacement.IsExactFitZeroKerf);
        Assert.True(partialPlacement.IsPartialKerfOverhang);
        Assert.Equal(Mm("1").InternalValue, partialPlacement.AccountedKerf.InternalValue);
        Assert.Equal(Mm("2").InternalValue, partialPlacement.BladeOverhangLength.InternalValue);
        Assert.Equal(Mm("3").InternalValue, partialModel.EffectiveSettings.BladeWidth.InternalValue);
    }

    [Fact]
    public void FromCommittedResult_rejects_null_result()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            CutSheetReportModel.FromCommittedResult(null!);
        });
    }

    [Fact]
    public void LengthTotalFormatter_formats_totals_above_ten_kilometers_and_exact_grid_without_rounding()
    {
        var twelveKmInUnits = checked(12_000L * 1_600_000L);
        Assert.True(twelveKmInUnits > LengthOperations.MaxInternalUnits);

        Assert.Equal("12000", LengthTotalFormatter.FormatInternalUnits(twelveKmInUnits, LengthUnit.Meter));
        Assert.Equal("1200000", LengthTotalFormatter.FormatInternalUnits(twelveKmInUnits, LengthUnit.Centimeter));
        Assert.Equal("12000000", LengthTotalFormatter.FormatInternalUnits(twelveKmInUnits, LengthUnit.Millimeter));

        Assert.Equal("0", LengthTotalFormatter.FormatInternalUnits(0, LengthUnit.Millimeter));
        Assert.Equal("0.000625", LengthTotalFormatter.FormatInternalUnits(1, LengthUnit.Millimeter));
        Assert.Equal("0.0000625", LengthTotalFormatter.FormatInternalUnits(1, LengthUnit.Centimeter));
        Assert.Equal("0.000000625", LengthTotalFormatter.FormatInternalUnits(1, LengthUnit.Meter));

        var beyondMaxPlusOneTick = checked(LengthOperations.MaxInternalUnits + 1L);
        Assert.Equal("10000000.000625", LengthTotalFormatter.FormatInternalUnits(beyondMaxPlusOneTick, LengthUnit.Millimeter));

        Assert.Throws<ArgumentNullException>(() =>
        {
            LengthTotalFormatter.FormatInternalUnits(1, null!);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            LengthTotalFormatter.FormatInternalUnits(-1, LengthUnit.Millimeter);
        });
    }

    [Fact]
    public void CutSheetPdfDocument_validates_inputs_defensively_copies_bytes_and_builds_safe_filename()
    {
        var jobId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var fileName = CutSheetPdfDocument.BuildSuggestedFileName(jobId);
        Assert.Equal("cut-sheet-aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee.pdf", fileName);

        Assert.Throws<ArgumentException>(() =>
        {
            CutSheetPdfDocument.BuildSuggestedFileName(Guid.Empty);
        });

        var source = new byte[] { 0x25, 0x50, 0x44, 0x46 };
        var doc = new CutSheetPdfDocument(source, fileName, 2);
        source[0] = 0x00;

        Assert.Equal(CutSheetPdfDocument.PdfContentType, doc.ContentType);
        Assert.Equal(2, doc.PageCount);
        Assert.Equal(0x25, doc.Content.Span[0]);
        Assert.Equal(0x25, doc.ToArray()[0]);

        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = new CutSheetPdfDocument(null!, fileName, 1);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new CutSheetPdfDocument([], fileName, 1);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new CutSheetPdfDocument([1], "   ", 1);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new CutSheetPdfDocument([1], fileName, 0);
        });
    }

    private static Length Mm(string value)
    {
        return LengthOperations.Parse(value, LengthUnit.Millimeter, allowZero: true);
    }

    private static CommittedJobResult WrapCommitted(CuttingPlan plan)
    {
        var limits = EffectiveExecutionLimits.Create().Value!;
        return new CommittedJobResult(
            Guid.Parse("12345678-1234-1234-1234-123456789012"),
            JobStatus.Succeeded,
            JobTerminationReason.Completed,
            plan.SolverTerminationReason,
            limits,
            plan,
            new DateTime(2026, 12, 22, 8, 30, 0, DateTimeKind.Utc));
    }
}
