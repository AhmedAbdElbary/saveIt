using System.Text;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Infrastructure.Reporting;
using UglyToad.PdfPig;

namespace CuttingOptimizer.IntegrationTests;

public class SkiaCutSheetPdfRendererTests
{
    private static readonly DateTime FixedCommittedAtUtc = new(2026, 12, 22, 8, 30, 0, DateTimeKind.Utc);
    private static readonly Guid FixedJobId = Guid.Parse("7f8d9c0b-1a2b-3c4d-5e6f-001122334455");

    [Fact]
    public void Render_actual_cut_full_kerf_exact_fit_and_near_fit_produces_semantic_pdf()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("3", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("10", LengthUnit.Millimeter),
            boundaryPolicy: ActualCutBoundaryPolicy.RequireFullKerf,
            objective: OptimizationObjective.BarsThenWaste);

        var demand = new RequiredPiece[]
        {
            new("EXACT", Parse("100", LengthUnit.Millimeter), 1),
            new("A48", Parse("48", LengthUnit.Millimeter), 1),
            new("B49", Parse("49", LengthUnit.Millimeter), 1)
        };

        var problem = CuttingProblemFactory.Create("Steel", "Flat Bar", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [
                    new([new("EXACT", 0, Parse("100", LengthUnit.Millimeter))]),
                    new([new("A48", 0, Parse("48", LengthUnit.Millimeter)), new("B49", 0, Parse("49", LengthUnit.Millimeter))])
                ],
                "PortfolioHeuristic",
                "1.0.0",
                SolverTerminationReason.Completed)).Value!;

        var renderer = new SkiaCutSheetPdfRenderer();
        var model = CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed));
        var doc = renderer.Render(model);

        Assert.Equal(CutSheetPdfDocument.PdfContentType, doc.ContentType);
        Assert.Equal($"cut-sheet-{FixedJobId:D}.pdf", doc.SuggestedFileName);
        Assert.True(doc.PageCount >= 2);
        AssertStartsWithPdfHeader(doc.Content.Span);

        using var pdf = PdfDocument.Open(doc.ToArray());
        Assert.Equal(doc.PageCount, pdf.NumberOfPages);
        Assert.Contains($"Cut Sheet - {FixedJobId:D}", pdf.Information.Title, StringComparison.Ordinal);

        var allText = ExtractAllText(pdf);
        AssertContainsAll(
            allText,
            FixedJobId.ToString("D"),
            "Succeeded",
            "Completed",
            "ActualCut",
            "RequireFullKerf",
            "BarsThenWaste",
            "Optimality proven",
            "false",
            "PortfolioHeuristic",
            "Exact fit (0 kerf, ActualCut)",
            "EXACT",
            "A48",
            "B49",
            "200 mm",
            "197 mm",
            "3 mm");

        var fontNames = ExtractFontNames(pdf);
        Assert.Contains(fontNames, static name =>
        {
            return name.Contains("IBMPlexSans", StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Render_partial_kerf_overhang_distinguishes_blade_width_from_accounted_kerf()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("3", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter),
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);

        var problem = CuttingProblemFactory.Create("Aluminum", "Extrusion", settings, [new("OVERHANG-99", Parse("99", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("OVERHANG-99", 0, Parse("99", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0",
                SolverTerminationReason.Completed)).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var text = ExtractAllText(pdf);

        AssertContainsAll(
            text,
            "AllowPartialKerfAtStockEnd",
            "Blade width: 3 mm",
            "Accounted kerf: 1 mm",
            "Partial kerf overhang: 2 mm beyond stock end",
            "blade overhang outside usable stock is not charged");
    }

    [Fact]
    public void Render_conservative_trims_and_sixty_thirty_five_objective_tradeoff()
    {
        // Fixture: S=120, Ts=5, Te=5; [50, 54]; K=3 conservative -> 104 pieces + 6 kerf + 10 trims.
        var trimmedSettings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("120", LengthUnit.Millimeter),
            Parse("3", LengthUnit.Millimeter),
            KerfAccountingMode.ConservativePerPiece,
            Parse("5", LengthUnit.Millimeter),
            startTrim: Parse("5", LengthUnit.Millimeter),
            endTrim: Parse("5", LengthUnit.Millimeter));
        var trimmedProblem = CuttingProblemFactory.Create(
            "Steel",
            "Angle",
            trimmedSettings,
            [new("P50", Parse("50", LengthUnit.Millimeter), 1), new("P54", Parse("54", LengthUnit.Millimeter), 1)]).Value!;
        var trimmedPlan = CuttingPlanValidator.Validate(
            trimmedProblem,
            CuttingPlanCandidate.FromProblem(
                trimmedProblem,
                [new([new("P50", 0, Parse("50", LengthUnit.Millimeter)), new("P54", 0, Parse("54", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0")).Value!;

        var trimmedDoc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(trimmedPlan, JobStatus.Succeeded, JobTerminationReason.Completed)));
        using (var pdf = PdfDocument.Open(trimmedDoc.ToArray()))
        {
            AssertContainsAll(
                ExtractAllText(pdf),
                "ConservativePerPiece",
                "Usable stock: 110 mm",
                "104 mm",
                "6 mm",
                "10 mm",
                "120 mm",
                "Not reported");
        }

        // Fixture: S=100, K=0, trims=0, threshold=10; [60, 35] -> WasteThenBars uses 2 bars with 40/65 reusable remnants.
        var wasteSettings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("10", LengthUnit.Millimeter),
            objective: OptimizationObjective.WasteThenBars);
        var wasteProblem = CuttingProblemFactory.Create(
            "Brass",
            "Rod",
            wasteSettings,
            [new("A60", Parse("60", LengthUnit.Millimeter), 1), new("B35", Parse("35", LengthUnit.Millimeter), 1)]).Value!;
        var twoBarPlan = CuttingPlanValidator.Validate(
            wasteProblem,
            CuttingPlanCandidate.FromProblem(
                wasteProblem,
                [new([new("A60", 0, Parse("60", LengthUnit.Millimeter))]), new([new("B35", 0, Parse("35", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0")).Value!;

        var wasteDoc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(twoBarPlan, JobStatus.Succeeded, JobTerminationReason.Completed)));
        using (var pdf = PdfDocument.Open(wasteDoc.ToArray()))
        {
            AssertContainsAll(
                ExtractAllText(pdf),
                "WasteThenBars",
                "Reusable remnants: 105 mm",
                "Discarded material: 0 mm",
                "Remnant [R]: 40 mm",
                "Remnant [R]: 65 mm");
        }
    }

    [Fact]
    public void Render_interrupted_plans_preserve_cancelled_and_timed_out_status_and_raw_stop()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));
        var problem = CuttingProblemFactory.Create("Steel", "Bar", settings, [new("P1", Parse("50", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("P1", 0, Parse("50", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0",
                SolverTerminationReason.Completed)).Value!;

        var cancelledDoc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(
                Wrap(plan, JobStatus.Cancelled, JobTerminationReason.Cancelled, SolverTerminationReason.Completed)));
        using (var pdf = PdfDocument.Open(cancelledDoc.ToArray()))
        {
            AssertContainsAll(
                ExtractAllText(pdf),
                "INTERRUPTED RESULT",
                "STATUS: Cancelled",
                "NOT A COMPLETED SUCCESS",
                "Committed winning reason: Cancelled",
                "Raw solver stop reason: Completed");
        }

        var timedOutDoc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(
                Wrap(plan, JobStatus.TimedOut, JobTerminationReason.TimedOut, SolverTerminationReason.TimedOut)));
        using (var pdf = PdfDocument.Open(timedOutDoc.ToArray()))
        {
            AssertContainsAll(
                ExtractAllText(pdf),
                "INTERRUPTED RESULT",
                "STATUS: TimedOut",
                "Committed winning reason: TimedOut",
                "Raw solver stop reason: TimedOut");
        }
    }

    [Fact]
    public void Render_non_ascii_material_and_profile_covered_by_ibm_plex_sans_extract_losslessly()
    {
        var material = "Stahl-ÄÖÜ / Сталь / Ατσάλι";
        var profile = "Rohr (Ø42×3) — café";
        var settings = new CuttingSettings(
            LengthUnit.Centimeter,
            Parse("100", LengthUnit.Centimeter),
            Parse("0.3", LengthUnit.Centimeter),
            KerfAccountingMode.ActualCut,
            Parse("10", LengthUnit.Centimeter));
        var problem = CuttingProblemFactory.Create(material, profile, settings, [new("L1", Parse("50", LengthUnit.Centimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new([new("L1", 0, Parse("50", LengthUnit.Centimeter))])], "Heuristic", "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var text = ExtractAllText(pdf);
        AssertContainsAll(text, "ÄÖÜ", "Сталь", "Ατσάλι", "Ø42×3", "café", "cm");
    }

    [Fact]
    public void Render_unsupported_glyph_throws_explicit_exception_naming_code_point()
    {
        // CJK U+92FC ('鋼') is outside IBM Plex Sans Extended Latin / Cyrillic / Greek coverage.
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));
        var problem = CuttingProblemFactory.Create("鋼材", "Tube", settings, [new("P1", Parse("50", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new([new("P1", 0, Parse("50", LengthUnit.Millimeter))])], "Heuristic", "1.0.0")).Value!;

        var ex = Assert.Throws<CutSheetRenderingException>(() =>
        {
            new SkiaCutSheetPdfRenderer().Render(
                CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));
        });

        Assert.Contains("U+92FC", ex.Message, StringComparison.Ordinal);
        Assert.Contains("material", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Steel\nBar", "Tube", "material", "U+000A")]
    [InlineData("Steel", "Tube\tA", "profile", "U+0009")]
    public void Render_uncovered_control_character_throws_explicit_exception_naming_code_point(
        string material,
        string profile,
        string expectedField,
        string expectedCodePoint)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));
        var problem = CuttingProblemFactory.Create(material, profile, settings, [new("P1", Parse("50", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new([new("P1", 0, Parse("50", LengthUnit.Millimeter))])], "Heuristic", "1.0.0")).Value!;

        var ex = Assert.Throws<CutSheetRenderingException>(() =>
        {
            new SkiaCutSheetPdfRenderer().Render(
                CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));
        });

        Assert.Contains(expectedCodePoint, ex.Message, StringComparison.Ordinal);
        Assert.Contains(expectedField, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_many_bars_paginates_cleanly_without_clipping_and_numbers_all_pages()
    {
        const int barCount = 32;
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("1000", LengthUnit.Millimeter),
            Parse("3", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("50", LengthUnit.Millimeter));

        var demand = new RequiredPiece[barCount];
        var bars = new CandidateBar[barCount];
        for (var i = 0; i < barCount; i++)
        {
            var lineId = $"LINE-{i + 1:D2}";
            demand[i] = new RequiredPiece(lineId, Parse("800", LengthUnit.Millimeter), 1);
            bars[i] = new CandidateBar([new(lineId, 0, Parse("800", LengthUnit.Millimeter))]);
        }

        var problem = CuttingProblemFactory.Create("Steel", "Beam", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, bars, "Heuristic", "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        Assert.True(doc.PageCount >= 4);

        using var pdf = PdfDocument.Open(doc.ToArray());
        Assert.Equal(doc.PageCount, pdf.NumberOfPages);

        var allText = ExtractAllText(pdf);
        for (var p = 1; p <= pdf.NumberOfPages; p++)
        {
            var pageText = pdf.GetPage(p).Text;
            Assert.Contains($"Page {p} of {pdf.NumberOfPages}", pageText, StringComparison.Ordinal);
        }

        for (var i = 0; i < barCount; i++)
        {
            Assert.Contains($"Bar {i + 1} (index {i})", allText, StringComparison.Ordinal);
            Assert.Contains($"LINE-{i + 1:D2}", allText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Render_single_bar_with_many_placements_continues_table_across_pages()
    {
        const int pieceCount = 80;
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("1000", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));

        var demand = new RequiredPiece[] { new("NARROW", Parse("10", LengthUnit.Millimeter), pieceCount) };
        var placements = new CandidatePlacement[pieceCount];
        for (var i = 0; i < pieceCount; i++)
        {
            placements[i] = new CandidatePlacement("NARROW", i, Parse("10", LengthUnit.Millimeter));
        }

        var problem = CuttingProblemFactory.Create("Copper", "Strip", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new(placements)], "Heuristic", "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        Assert.True(doc.PageCount >= 3);

        using var pdf = PdfDocument.Open(doc.ToArray());
        var text = ExtractAllText(pdf);
        Assert.Contains("Bar 1 (index 0) — Placements (continued)", text, StringComparison.Ordinal);
        for (var seq = 1; seq <= pieceCount; seq++)
        {
            Assert.Contains($"#{seq}", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Render_first_bar_overflowing_legend_page_moves_or_splits_without_entering_footer()
    {
        // Non-interrupted geometry (pt, top-down): bodyTop=82, BodyBottom=535, usable=453.
        // Pattern heading=16.54, legend+gap=30 -> legend page capacity=406.46, fresh page capacity=436.46.
        // Single-bar chrome=107, row=13.5:
        //   22 rows -> 404.0 (just fits on legend page)
        //   24 rows -> 431.0 (overflows legend page, just fits intact on fresh page)
        //   25 rows -> 444.5 (overflows fresh page, must split with header repeated)
        var doc22 = RenderSingleBarWithPlacements(22);
        AssertNoPlacementTextInFooter(doc22);
        using (var pdf22 = PdfDocument.Open(doc22.ToArray()))
        {
            Assert.Equal(2, pdf22.NumberOfPages);
            Assert.Contains("Bar 1 (index 0)", pdf22.GetPage(2).Text, StringComparison.Ordinal);
        }

        var doc24 = RenderSingleBarWithPlacements(24);
        AssertNoPlacementTextInFooter(doc24);
        using (var pdf24 = PdfDocument.Open(doc24.ToArray()))
        {
            Assert.Equal(3, pdf24.NumberOfPages);
            Assert.Contains("Bar 1 (index 0)", pdf24.GetPage(3).Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Placements (continued)", ExtractAllText(pdf24), StringComparison.Ordinal);
            for (var seq = 1; seq <= 24; seq++)
            {
                Assert.Contains($"#{seq}", pdf24.GetPage(3).Text, StringComparison.Ordinal);
            }
        }

        var doc25 = RenderSingleBarWithPlacements(25);
        AssertNoPlacementTextInFooter(doc25);
        using (var pdf25 = PdfDocument.Open(doc25.ToArray()))
        {
            Assert.Equal(3, pdf25.NumberOfPages);
            var text = ExtractAllText(pdf25);
            Assert.Contains("Bar 1 (index 0) — Placements (continued)", text, StringComparison.Ordinal);
            for (var seq = 1; seq <= 25; seq++)
            {
                Assert.Contains($"#{seq}", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Render_max_width_64_char_ids_wrap_within_both_tables_and_paginate_without_footer_overlap()
    {
        var maxId = new string('W', 64);
        const int rowCount = 24;
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("1000", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));

        var demand = new RequiredPiece[] { new(maxId, Parse("10", LengthUnit.Millimeter), rowCount) };
        var placements = new CandidatePlacement[rowCount];
        for (var i = 0; i < rowCount; i++)
        {
            placements[i] = new CandidatePlacement(maxId, i, Parse("10", LengthUnit.Millimeter));
        }

        var problem = CuttingProblemFactory.Create("Steel", "Bar", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new(placements)], "Heuristic", "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        AssertNoPlacementTextInFooter(doc);

        using var pdf = PdfDocument.Open(doc.ToArray());

        // Demand table: Line ID column ends before c2 = Margin (36) + DemandColLineIdWidth (220) + 6 = 262 pt.
        const double demandLengthColLeft = 36.0 + 220.0 + 6.0;
        var page1 = pdf.GetPage(1);
        var demandWLetters = page1.Letters
            .Where(static letter =>
            {
                return letter.Value == "W"
                    && letter.BoundingBox.Left >= 36.0
                    && letter.BoundingBox.Top < 380.0
                    && letter.BoundingBox.Bottom >= 60.0;
            })
            .ToList();
        Assert.Equal(64, demandWLetters.Count);
        var maxDemandWRight = demandWLetters.Max(static letter =>
        {
            return letter.BoundingBox.Right;
        });
        Assert.True(
            maxDemandWRight <= demandLengthColLeft - 1.0,
            $"Demand table 64-'W' ID overflowed into length column (right={maxDemandWRight:F2}, lengthColLeft={demandLengthColLeft:F2}).");

        // Placement table: Line ID column ends before colInst = Margin (36) + 8 + 260 = 304 pt.
        const double placementInstColLeft = 36.0 + 8.0 + 260.0;
        var placementWLetters = 0;
        for (var p = 2; p <= pdf.NumberOfPages; p++)
        {
            var page = pdf.GetPage(p);
            var wLetters = page.Letters
                .Where(static letter =>
                {
                    return letter.Value == "W"
                        && letter.BoundingBox.Left >= 36.0 + 8.0 + 30.0
                        && letter.BoundingBox.Bottom >= 60.0;
                })
                .ToList();
            if (wLetters.Count == 0)
            {
                continue;
            }

            placementWLetters += wLetters.Count;
            var maxPlacementWRight = wLetters.Max(static letter =>
            {
                return letter.BoundingBox.Right;
            });
            Assert.True(
                maxPlacementWRight <= placementInstColLeft - 1.0,
                $"Page {p}: placement table 64-'W' ID overflowed into Inst column (right={maxPlacementWRight:F2}, instColLeft={placementInstColLeft:F2}).");
        }

        Assert.Equal(rowCount * 64, placementWLetters);
        var allText = ExtractAllText(pdf);
        for (var seq = 1; seq <= rowCount; seq++)
        {
            Assert.Contains($"#{seq}", allText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Render_thousand_tiny_pieces_preserves_physical_remainder_and_marks_enlarged_cues_not_to_scale()
    {
        const int pieceCount = 1000;
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("10000", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("100", LengthUnit.Millimeter));

        var demand = new RequiredPiece[] { new("TINY", Parse("1", LengthUnit.Millimeter), pieceCount) };
        var placements = new CandidatePlacement[pieceCount];
        for (var i = 0; i < pieceCount; i++)
        {
            placements[i] = new CandidatePlacement("TINY", i, Parse("1", LengthUnit.Millimeter));
        }

        var problem = CuttingProblemFactory.Create("Steel", "Shim", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new(placements)], "Heuristic", "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var page2Text = pdf.GetPage(2).Text;

        // 1,000 x 1 mm pieces consume 10% (74.4 pt) of the 744 pt diagram; 9,000 mm remainder must occupy 90% (669.6 pt).
        Assert.Contains("R 9000", page2Text, StringComparison.Ordinal);
        Assert.Contains("not to scale", page2Text, StringComparison.OrdinalIgnoreCase);

        // Verify the "R 9000" label is centered in the physical 90% remainder region (around x = 44 + 74.4 + 334.8 = 453 pt).
        var r9000Words = pdf.GetPage(2).GetWords()
            .Where(static w =>
            {
                return w.Text == "9000";
            })
            .ToList();
        Assert.Contains(r9000Words, static w =>
        {
            return w.BoundingBox.Left > 300.0 && w.BoundingBox.Right < 600.0;
        });
    }

    [Fact]
    public void Render_tiny_trim_and_kerf_marks_enlarged_cues_without_shifting_piece_boundary()
    {
        // S=10000, Ts=1, Te=1, K=3, minReusable=10; piece=4995 + kerf=3 + remainder=5000.
        // Piece is 49.95% of bar (371.6 pt); trim (0.074 pt) and kerf (0.223 pt) are below min visible width.
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("10000", LengthUnit.Millimeter),
            Parse("3", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("10", LengthUnit.Millimeter),
            startTrim: Parse("1", LengthUnit.Millimeter),
            endTrim: Parse("1", LengthUnit.Millimeter));

        var problem = CuttingProblemFactory.Create(
            "Steel",
            "Long Bar",
            settings,
            [new("MAIN", Parse("4995", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("MAIN", 0, Parse("4995", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var page2Text = pdf.GetPage(2).Text;

        Assert.Contains("R 5000", page2Text, StringComparison.Ordinal);
        Assert.Contains("not to scale", page2Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Render_partial_kerf_overhang_with_end_trim_draws_overhang_after_end_trim()
    {
        // Fixture: 100 mm stock, 5 mm end trim, 94 mm piece, 3 mm blade under AllowPartialKerfAtStockEnd
        // -> 1 mm accounted kerf, 2 mm overhang, usable = 95 mm.
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("3", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter),
            endTrim: Parse("5", LengthUnit.Millimeter),
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);

        var problem = CuttingProblemFactory.Create(
            "Aluminum",
            "Extrusion",
            settings,
            [new("OH-94", Parse("94", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("OH-94", 0, Parse("94", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0",
                SolverTerminationReason.Completed)).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var page = pdf.GetPage(2);
        var paths = page.Paths;

        var endTrimFillIndex = -1;
        var overhangFillIndex = -1;

        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            if (!path.IsFilled || path.FillColor is null)
            {
                continue;
            }

            var bounds = path.GetBoundingRectangle();
            if (bounds is null || bounds.Value.Bottom < 200.0)
            {
                continue;
            }

            var rgb = path.FillColor.ToRGBValues();

            // End-trim fill #E0E0E0 (0.878, 0.878, 0.878) spanning x ~ [750.8, 788.0], width ~ 37.2 pt.
            if (Math.Abs(rgb.r - (224.0 / 255.0)) < 0.02
                && Math.Abs(rgb.g - (224.0 / 255.0)) < 0.02
                && Math.Abs(rgb.b - (224.0 / 255.0)) < 0.02
                && bounds.Value.Width > 30.0
                && bounds.Value.Width < 45.0)
            {
                endTrimFillIndex = i;
            }

            // Overhang fill #DA1E28 (0.855, 0.118, 0.157) with width ~ 6 pt at the usable right edge.
            if (Math.Abs(rgb.r - (218.0 / 255.0)) < 0.02
                && Math.Abs(rgb.g - (30.0 / 255.0)) < 0.02
                && Math.Abs(rgb.b - (40.0 / 255.0)) < 0.02
                && bounds.Value.Width > 4.0
                && bounds.Value.Width < 8.0)
            {
                overhangFillIndex = i;
            }
        }

        Assert.True(endTrimFillIndex >= 0, "Expected end-trim fill rectangle on page 2.");
        Assert.True(overhangFillIndex >= 0, "Expected overhang indicator fill rectangle on page 2.");
        Assert.True(
            overhangFillIndex > endTrimFillIndex,
            $"Overhang indicator (path {overhangFillIndex}) must be drawn after end trim (path {endTrimFillIndex}) so the trim does not erase it.");
    }

    [Fact]
    public void Render_long_accounting_line_with_enlarged_cue_wraps_inside_card_and_clears_ticks()
    {
        // Valid near-10 km values with 0.000625 mm (1 internal unit) precision force both a long accounting line
        // and enlarged cues for the sub-point start/end trims and kerf.
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("9999999.999375", LengthUnit.Millimeter),
            Parse("1234567.890625", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("9999999.999375", LengthUnit.Millimeter),
            startTrim: Parse("0.000625", LengthUnit.Millimeter),
            endTrim: Parse("0.000625", LengthUnit.Millimeter));

        var problem = CuttingProblemFactory.Create(
            "Steel",
            "Long Fractional Bar",
            settings,
            [new("FRAC", Parse("4321098.765625", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("FRAC", 0, Parse("4321098.765625", LengthUnit.Millimeter))])],
                "Heuristic",
                "1.0.0")).Value!;

        var report = CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed));
        var doc = new SkiaCutSheetPdfRenderer().Render(report);

        AssertNoPlacementTextInFooter(doc);

        using var pdf = PdfDocument.Open(doc.ToArray());
        var page = pdf.GetPage(2);

        // Card spans x = [Margin (36), Margin + ContentWidth (806)]; accounting text starts at x = 44 with 8 pt right padding.
        const double cardInnerRight = 36.0 + 770.0 - 8.0; // 798 pt
        var acctWords = page.GetWords()
            .Where(static w =>
            {
                return w.Text is "Stock:" or "StartTrim" or "EndTrim" or "AccountedKerf" or "Discarded:" or "Enlarged" or "scale" or "mm";
            })
            .ToList();
        Assert.NotEmpty(acctWords);

        var maxWordRight = acctWords.Max(static w =>
        {
            return w.BoundingBox.Right;
        });
        Assert.True(
            maxWordRight <= cardInnerRight + 0.5,
            $"Accounting line/note overflowed card inner right edge (right={maxWordRight:F2}, cardInnerRight={cardInnerRight:F2}).");

        Assert.Contains("Enlarged cue(s) not to scale", page.Text, StringComparison.Ordinal);

        // A length must stay whole on one line: its label and full value share a baseline.
        // Group letters by baseline rather than relying on PdfPig word segmentation, which splits
        // around 'c' in IBM Plex Sans on Linux (e.g. "Disc" + "arded:").
        var discardedText = LengthOperations.Format(report.Bars[0].DiscardedLength);
        var expectedAccountingFragment = $"Discarded:{discardedText}{report.Unit.Symbol}";
        var baselineLines = page.Letters
            .GroupBy(static letter =>
            {
                return Math.Round(letter.StartBaseLine.Y * 2.0) / 2.0;
            })
            .Select(static group =>
            {
                return string.Concat(
                    group
                        .OrderBy(static letter =>
                        {
                            return letter.BoundingBox.Left;
                        })
                        .Where(static letter =>
                        {
                            return !string.IsNullOrWhiteSpace(letter.Value);
                        })
                        .Select(static letter =>
                        {
                            return letter.Value;
                        }));
            })
            .ToList();
        Assert.Contains(baselineLines, line =>
        {
            return line.Contains(expectedAccountingFragment, StringComparison.Ordinal);
        });

        // Confirm enlarged cue ticks stay above (clear of) the accounting text.
        // Diagram bottom in PdfPig bottom-up coords: 595 - (82 + 16.54 + 20 + 10 + 22 + 6 + 32) = 406.46 pt; ticks end at 402.46 pt.
        const double tickBottomPdfY = 402.46;
        var acctLineWords = page.GetWords()
            .Where(static w =>
            {
                return w.BoundingBox.Top < 410.0 && w.BoundingBox.Top > 375.0;
            })
            .ToList();
        Assert.NotEmpty(acctLineWords);
        var maxAcctTop = acctLineWords.Max(static w =>
        {
            return w.BoundingBox.Top;
        });
        Assert.True(
            maxAcctTop < tickBottomPdfY - 1.0,
            $"Accounting text collides with enlarged cue ticks (acctTop={maxAcctTop:F2}, tickBottom={tickBottomPdfY:F2}).");
    }

    [Fact]
    public void Render_aggregate_totals_over_ten_kilometers_format_without_overflow_or_rounding()
    {
        var settings = new CuttingSettings(
            LengthUnit.Meter,
            Parse("5000", LengthUnit.Meter),
            Parse("0", LengthUnit.Meter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Meter));
        var demand = new RequiredPiece[] { new("LONG", Parse("5000", LengthUnit.Meter), 3) };
        var bars = new CandidateBar[]
        {
            new([new("LONG", 0, Parse("5000", LengthUnit.Meter))]),
            new([new("LONG", 1, Parse("5000", LengthUnit.Meter))]),
            new([new("LONG", 2, Parse("5000", LengthUnit.Meter))])
        };

        var problem = CuttingProblemFactory.Create("Cable", "Drum", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, bars, "Heuristic", "1.0.0")).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var text = ExtractAllText(pdf);
        Assert.Contains("15000 m", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_respects_cancellation_and_null_guard()
    {
        var renderer = new SkiaCutSheetPdfRenderer();
        Assert.Throws<ArgumentNullException>(() =>
        {
            renderer.Render(null!);
        });

        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("100", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));
        var problem = CuttingProblemFactory.Create("Steel", "Bar", settings, [new("P1", Parse("50", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new([new("P1", 0, Parse("50", LengthUnit.Millimeter))])], "Heuristic", "1.0.0")).Value!;
        var model = CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
        {
            renderer.Render(model, cts.Token);
        });
    }

    [Fact]
    public void Render_max_length_algorithm_name_and_version_truncates_footer_and_preserves_summary()
    {
        var maxName = new string('W', 128);
        var maxVersion = new string('W', 128);

        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("1000", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));
        var problem = CuttingProblemFactory.Create("Steel", "Bar", settings, [new("P1", Parse("500", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("P1", 0, Parse("500", LengthUnit.Millimeter))])],
                maxName,
                maxVersion)).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        const double marginLeft = 36.0;
        const double marginRight = 36.0 + 770.0; // 806 pt
        const double footerCeilingPdfY = 36.0 + 24.0; // 60 pt

        using var pdf = PdfDocument.Open(doc.ToArray());
        Assert.True(pdf.NumberOfPages >= 2);

        for (var p = 1; p <= pdf.NumberOfPages; p++)
        {
            var page = pdf.GetPage(p);
            var footerWords = page.GetWords()
                .Where(static w =>
                {
                    return w.BoundingBox.Top <= footerCeilingPdfY;
                })
                .ToList();
            Assert.NotEmpty(footerWords);

            var pageWord = Assert.Single(footerWords, static w =>
            {
                return w.Text == "Page";
            });
            var pageNumberWords = footerWords
                .Where(w =>
                {
                    return w.BoundingBox.Left >= pageWord.BoundingBox.Left - 0.5;
                })
                .ToList();
            var pageNumberLeft = pageNumberWords.Min(static w =>
            {
                return w.BoundingBox.Left;
            });
            var leftFooterWords = footerWords
                .Where(w =>
                {
                    return w.BoundingBox.Left < pageNumberLeft - 0.5;
                })
                .ToList();
            Assert.NotEmpty(leftFooterWords);

            var minLeft = footerWords.Min(static w =>
            {
                return w.BoundingBox.Left;
            });
            var maxRight = footerWords.Max(static w =>
            {
                return w.BoundingBox.Right;
            });
            Assert.True(
                minLeft >= marginLeft - 0.5,
                $"Page {p}: footer starts outside left margin (left={minLeft:F2}, margin={marginLeft:F2}).");
            Assert.True(
                maxRight <= marginRight + 0.5,
                $"Page {p}: footer overflows right margin (right={maxRight:F2}, margin={marginRight:F2}).");

            var maxLeftFooterRight = leftFooterWords.Max(static w =>
            {
                return w.BoundingBox.Right;
            });
            Assert.True(
                maxLeftFooterRight < pageNumberLeft - 1.0,
                $"Page {p}: left footer overlaps page number (leftFooterRight={maxLeftFooterRight:F2}, pageNumberLeft={pageNumberLeft:F2}).");

            var leftFooterNoWs = string.Concat(
                page.Letters
                    .Where(l =>
                    {
                        return l.BoundingBox.Top <= footerCeilingPdfY
                            && l.BoundingBox.Left < pageNumberLeft - 0.5
                            && !string.IsNullOrWhiteSpace(l.Value);
                    })
                    .OrderBy(static l =>
                    {
                        return l.BoundingBox.Left;
                    })
                    .Select(static l =>
                    {
                        return l.Value;
                    }));
            Assert.Contains("Optimalityproven:false", leftFooterNoWs, StringComparison.Ordinal);
            Assert.Contains("Font:IBMPlexSans(OFL-1.1)", leftFooterNoWs, StringComparison.Ordinal);
        }

        // Summary page (page 1), left column (Box 1), must still contain the complete 128-char algorithm name and version.
        const double summaryBox1Right = 36.0 + ((770.0 - 20.0) / 3.0);
        var summaryNoWs = string.Concat(
            pdf.GetPage(1).Letters
                .Where(static l =>
                {
                    return l.BoundingBox.Top > footerCeilingPdfY
                        && l.BoundingBox.Right <= summaryBox1Right + 1.0
                        && !string.IsNullOrWhiteSpace(l.Value);
                })
                .GroupBy(static l =>
                {
                    return Math.Round(l.StartBaseLine.Y * 2.0) / 2.0;
                })
                .OrderByDescending(static g =>
                {
                    return g.Key;
                })
                .SelectMany(static g =>
                {
                    return g.OrderBy(static l =>
                    {
                        return l.BoundingBox.Left;
                    });
                })
                .Select(static l =>
                {
                    return l.Value;
                }));
        Assert.Contains($"{maxName}v{maxVersion}", summaryNoWs, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_max_length_summary_fields_keep_termination_metadata_inside_summary_box()
    {
        var maxText = new string('W', 128);
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("1000", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));
        var problem = CuttingProblemFactory.Create(maxText, maxText, settings, [new("P1", Parse("500", LengthUnit.Millimeter), 1)]).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(
                problem,
                [new([new("P1", 0, Parse("500", LengthUnit.Millimeter))])],
                maxText,
                maxText)).Value!;

        var doc = new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));

        using var pdf = PdfDocument.Open(doc.ToArray());
        var page = pdf.GetPage(1);
        const double boxLeft = 36.0;
        const double boxWidth = 250.0;

        var boxBottoms = new List<double>();
        foreach (var path in page.Paths)
        {
            var bounds = path.GetBoundingRectangle();
            if (path.IsFilled
                && bounds is not null
                && Math.Abs(bounds.Value.Left - boxLeft) < 1.0
                && Math.Abs(bounds.Value.Width - boxWidth) < 1.0
                && bounds.Value.Height > 100.0)
            {
                boxBottoms.Add(bounds.Value.Bottom);
            }
        }

        var boxBottom = Assert.Single(boxBottoms);
        var lastMetadataLine = Assert.Single(
            page.Letters
                .Where(static l =>
                {
                    return l.StartBaseLine.X < boxLeft + boxWidth && !string.IsNullOrWhiteSpace(l.Value);
                })
                .GroupBy(static l =>
                {
                    return Math.Round(l.StartBaseLine.Y * 2.0) / 2.0;
                }),
            static line =>
            {
                var text = string.Concat(line
                    .OrderBy(static l =>
                    {
                        return l.StartBaseLine.X;
                    })
                    .Select(static l =>
                    {
                        return l.Value;
                    }));
                return text.StartsWith("Optimalityproven:", StringComparison.Ordinal);
            });

        Assert.True(
            lastMetadataLine.Key > boxBottom,
            $"Termination metadata baseline {lastMetadataLine.Key:F2} is below the summary box bottom {boxBottom:F2}.");
    }

    private static CutSheetPdfDocument RenderSingleBarWithPlacements(int pieceCount)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Parse("1000", LengthUnit.Millimeter),
            Parse("0", LengthUnit.Millimeter),
            KerfAccountingMode.ActualCut,
            Parse("0", LengthUnit.Millimeter));

        var demand = new RequiredPiece[] { new("P", Parse("10", LengthUnit.Millimeter), pieceCount) };
        var placements = new CandidatePlacement[pieceCount];
        for (var i = 0; i < pieceCount; i++)
        {
            placements[i] = new CandidatePlacement("P", i, Parse("10", LengthUnit.Millimeter));
        }

        var problem = CuttingProblemFactory.Create("Steel", "Bar", settings, demand).Value!;
        var plan = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new(placements)], "Heuristic", "1.0.0")).Value!;

        return new SkiaCutSheetPdfRenderer().Render(
            CutSheetReportModel.FromCommittedResult(Wrap(plan, JobStatus.Succeeded, JobTerminationReason.Completed)));
    }

    private static void AssertNoPlacementTextInFooter(CutSheetPdfDocument doc)
    {
        // PdfPig uses bottom-up coordinates; footer area starts at Margin (36) + FooterHeight (24) = 60 pt from bottom.
        const double bodyBottomPdfY = 36.0 + 24.0;
        using var pdf = PdfDocument.Open(doc.ToArray());
        for (var p = 1; p <= pdf.NumberOfPages; p++)
        {
            var page = pdf.GetPage(p);
            foreach (var word in page.GetWords())
            {
                // Check placement/row tokens (and anything above the footer text itself) against bodyBottom.
                if (word.Text.StartsWith("#", StringComparison.Ordinal))
                {
                    Assert.True(
                        word.BoundingBox.Bottom >= bodyBottomPdfY - 0.5,
                        $"Page {p}: placement '{word.Text}' extends into footer (bottom={word.BoundingBox.Bottom:F2}, bodyBottom={bodyBottomPdfY:F2}).");
                }
            }
        }
    }

    private static Length Parse(string text, LengthUnit unit)
    {
        return LengthOperations.Parse(text, unit, allowZero: true);
    }

    private static CommittedJobResult Wrap(
        CuttingPlan plan,
        JobStatus status,
        JobTerminationReason committedReason,
        SolverTerminationReason? rawReason = null)
    {
        var limits = EffectiveExecutionLimits.Create().Value!;
        return new CommittedJobResult(
            FixedJobId,
            status,
            committedReason,
            rawReason ?? plan.SolverTerminationReason,
            limits,
            plan,
            FixedCommittedAtUtc);
    }

    private static void AssertStartsWithPdfHeader(ReadOnlySpan<byte> bytes)
    {
        var prefix = Encoding.ASCII.GetString(bytes[..Math.Min(5, bytes.Length)]);
        Assert.Equal("%PDF-", prefix);
    }

    private static string ExtractAllText(PdfDocument pdf)
    {
        var builder = new StringBuilder();
        for (var i = 1; i <= pdf.NumberOfPages; i++)
        {
            builder.AppendLine(pdf.GetPage(i).Text);
        }

        return builder.ToString();
    }

    private static List<string> ExtractFontNames(PdfDocument pdf)
    {
        var names = new List<string>();
        for (var i = 1; i <= pdf.NumberOfPages; i++)
        {
            foreach (var letter in pdf.GetPage(i).Letters)
            {
                if (!string.IsNullOrEmpty(letter.FontName) && !names.Contains(letter.FontName, StringComparer.Ordinal))
                {
                    names.Add(letter.FontName);
                }
            }
        }

        return names;
    }

    private static void AssertContainsAll(string actual, params string[] expectedFragments)
    {
        foreach (var fragment in expectedFragments)
        {
            Assert.Contains(fragment, actual, StringComparison.Ordinal);
        }
    }
}
