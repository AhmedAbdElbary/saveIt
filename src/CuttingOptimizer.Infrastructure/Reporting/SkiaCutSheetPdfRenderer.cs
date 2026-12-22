using System.Globalization;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Settings;
using SkiaSharp;

namespace CuttingOptimizer.Infrastructure.Reporting;

/// <summary>
/// Renders committed 1D cutting-plan snapshots into A4 landscape vector PDF cut sheets using MIT-licensed
/// SkiaSharp and bundled SIL OFL-1.1 IBM Plex Sans fonts.
/// </summary>
public sealed class SkiaCutSheetPdfRenderer : ICutSheetPdfRenderer
{
    private const float LabelPadding = 3f;
    private const int DemandColLineIdWidth = 220;
    private const float DemandColLineIdTextWidth = DemandColLineIdWidth - 6f;
    private const int DemandColLengthWidth = 140;
    private const int DemandColQtyWidth = 100;
    private const int DemandColTotalWidth = 310;
    private const float PlacementColLineIdOffset = 36f;
    private const float PlacementColInstOffset = 260f;
    private const float PlacementColLineIdTextWidth = PlacementColInstOffset - PlacementColLineIdOffset - 6f;
    private const float BarDiagramLeft = CutSheetLayoutConstants.Margin + 8f;
    private const float BarDiagramWidth = CutSheetLayoutConstants.ContentWidth - 16f - CutSheetLayoutConstants.OverhangIndicatorWidth - 4f;
    private const float BarAccountingTextWidth = CutSheetLayoutConstants.ContentWidth - 16f;

    /// <summary>Creates a new stateless, thread-safe SkiaSharp cut-sheet PDF renderer.</summary>
    public SkiaCutSheetPdfRenderer()
    {
    }

    /// <inheritdoc />
    public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var fonts = BundledFontProvider.CreateFromResources();
            ValidateAllTextGlyphs(report, fonts);

            var unit = report.Unit;
            var fontSet = new FontSet(fonts);
            try
            {
                var pages = BuildPagePlans(report, fontSet, cancellationToken);
                var pdfBytes = RenderPdfBytes(report, pages, fontSet, cancellationToken);
                var fileName = CutSheetPdfDocument.BuildSuggestedFileName(report.JobId);
                return new CutSheetPdfDocument(pdfBytes, fileName, pages.Count);
            }
            finally
            {
                fontSet.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CutSheetRenderingException)
        {
            throw;
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException)
        {
            throw new CutSheetRenderingException(
                "SkiaSharp native library failed to load while rendering the PDF cut sheet. " +
                "Verify that SkiaSharp.NativeAssets.Linux.NoDependencies (on Linux) or platform native assets are deployed.",
                ex);
        }
        catch (Exception ex)
        {
            throw new CutSheetRenderingException(
                $"Failed to render PDF cut sheet for job '{report.JobId:D}': {ex.Message}",
                ex);
        }
    }

    private static void ValidateAllTextGlyphs(CutSheetReportModel report, BundledFontProvider fonts)
    {
        fonts.ValidateGlyphCoverage(report.Material, "material");
        fonts.ValidateGlyphCoverage(report.Profile, "profile");
        fonts.ValidateGlyphCoverage(report.AlgorithmName, "algorithmName");
        fonts.ValidateGlyphCoverage(report.AlgorithmVersion, "algorithmVersion");
        fonts.ValidateGlyphCoverage(report.Unit.Symbol, "unit.symbol");

        for (var i = 0; i < report.Demand.Count; i++)
        {
            fonts.ValidateGlyphCoverage(report.Demand[i].LineId, $"demand[{i}].lineId");
        }

        for (var b = 0; b < report.Bars.Count; b++)
        {
            var placements = report.Bars[b].Placements;
            for (var p = 0; p < placements.Count; p++)
            {
                fonts.ValidateGlyphCoverage(placements[p].LineId, $"bars[{b}].placements[{p}].lineId");
            }
        }
    }

    private static List<CutSheetPagePlan> BuildPagePlans(
        CutSheetReportModel report,
        FontSet fonts,
        CancellationToken cancellationToken)
    {
        var pages = new List<CutSheetPagePlan>();
        var bodyTop = CutSheetLayoutConstants.GetBodyTop(report.IsInterrupted);
        var usableHeight = CutSheetLayoutConstants.GetUsableBodyHeight(report.IsInterrupted);

        // Page 1: Summary + Settings + Totals + Balance + as many demand rows as fit.
        var summaryHeight = MeasureSummaryHeight(report, fonts);
        var demandIndex = 0;

        var firstPage = new CutSheetPagePlan();
        firstPage.IncludeSummary = true;
        var currentY = bodyTop + summaryHeight + CutSheetLayoutConstants.SectionGap;

        var demandHeaderNeeded = CutSheetLayoutConstants.HeadingFontSize * CutSheetLayoutConstants.LineHeightFactor
            + 4f + CutSheetLayoutConstants.TableHeaderHeight;
        var demandRowHeights = MeasureDemandRowHeights(report, fonts);

        if (demandIndex < report.Demand.Count
            && currentY + demandHeaderNeeded + demandRowHeights[demandIndex] <= CutSheetLayoutConstants.BodyBottom)
        {
            var availableForRows = CutSheetLayoutConstants.BodyBottom - currentY - demandHeaderNeeded;
            var take = CountFittingRows(demandRowHeights, demandIndex, availableForRows, ensureAtLeastOne: false);
            firstPage.DemandSlices.Add(new DemandSlice(demandIndex, take, isContinuation: false));
            currentY += demandHeaderNeeded + SumSliceHeight(demandRowHeights, demandIndex, take) + CutSheetLayoutConstants.SectionGap;
            demandIndex += take;
        }

        pages.Add(firstPage);

        // Overflow demand rows onto continuation pages.
        while (demandIndex < report.Demand.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var demandPage = new CutSheetPagePlan();
            var avail = usableHeight - demandHeaderNeeded;
            var take = CountFittingRows(demandRowHeights, demandIndex, avail, ensureAtLeastOne: true);
            demandPage.DemandSlices.Add(new DemandSlice(demandIndex, take, isContinuation: demandIndex > 0));
            demandIndex += take;
            pages.Add(demandPage);
        }

        // Start cutting patterns on a fresh page with legend at the top.
        var patternHeaderHeight = GetPatternHeaderHeight();
        var freshPatternPageCapacity = usableHeight - patternHeaderHeight;
        var patternPage = new CutSheetPagePlan();
        patternPage.IncludeLegend = true;
        patternPage.PatternHeaderTitle = "Cutting Patterns";
        var cursorY = bodyTop + patternHeaderHeight + CutSheetLayoutConstants.LegendHeight + CutSheetLayoutConstants.SectionGap;
        pages.Add(patternPage);

        for (var barIdx = 0; barIdx < report.Bars.Count; barIdx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bar = report.Bars[barIdx];
            var hasEnlargedCue = HasEnlargedSegmentCue(bar, BarDiagramWidth);
            var accountingHeight = MeasureBarAccountingHeight(bar, report.Unit.Symbol, hasEnlargedCue, fonts, out _);
            var singleBarChromeHeight = MeasureBarCardChromeHeight(accountingHeight);
            var placementRowHeights = MeasureBarPlacementRowHeights(bar, fonts);
            var totalCardHeight = singleBarChromeHeight + SumSliceHeight(placementRowHeights, 0, bar.Placements.Count);
            var remainingOnPage = CutSheetLayoutConstants.BodyBottom - cursorY;

            // If entire card fits on current page, place it intact (non-splitting).
            if (totalCardHeight <= remainingOnPage)
            {
                patternPage.BarSlices.Add(new BarSlice(bar, 0, bar.Placements.Count, includeDiagram: true, isContinuation: false, placementRowHeights));
                cursorY += totalCardHeight + CutSheetLayoutConstants.SectionGap;
                continue;
            }

            // If card fits on a fresh full page (accounting for its heading), move it intact to a new page.
            if (totalCardHeight <= freshPatternPageCapacity)
            {
                patternPage = new CutSheetPagePlan();
                patternPage.PatternHeaderTitle = "Cutting Patterns (continued)";
                pages.Add(patternPage);
                cursorY = bodyTop + patternHeaderHeight;

                patternPage.BarSlices.Add(new BarSlice(bar, 0, bar.Placements.Count, includeDiagram: true, isContinuation: false, placementRowHeights));
                cursorY += totalCardHeight + CutSheetLayoutConstants.SectionGap;
                continue;
            }

            // Very large bar: emit header + diagram + initial rows, then split table cleanly across pages.
            var firstRowHeight = bar.Placements.Count > 0 ? placementRowHeights[0] : 0f;
            if (patternPage.BarSlices.Count > 0
                || (patternPage.IncludeLegend && singleBarChromeHeight + firstRowHeight > remainingOnPage))
            {
                patternPage = new CutSheetPagePlan();
                patternPage.PatternHeaderTitle = "Cutting Patterns (continued)";
                pages.Add(patternPage);
                cursorY = bodyTop + patternHeaderHeight;
            }

            var placedIdx = 0;
            var firstAvail = Math.Max(0f, CutSheetLayoutConstants.BodyBottom - cursorY - singleBarChromeHeight);
            var firstTake = CountFittingRows(placementRowHeights, 0, firstAvail, ensureAtLeastOne: bar.Placements.Count > 0);
            patternPage.BarSlices.Add(new BarSlice(bar, 0, firstTake, includeDiagram: true, isContinuation: false, placementRowHeights));
            cursorY += singleBarChromeHeight + SumSliceHeight(placementRowHeights, 0, firstTake) + CutSheetLayoutConstants.SectionGap;
            placedIdx += firstTake;

            var continuationChromeHeight = CutSheetLayoutConstants.BarCardHeaderHeight
                + CutSheetLayoutConstants.TableHeaderHeight
                + CutSheetLayoutConstants.CardPadding;

            while (placedIdx < bar.Placements.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                patternPage = new CutSheetPagePlan();
                patternPage.PatternHeaderTitle = $"Cutting Patterns — Bar {bar.BarIndex + 1} (index {bar.BarIndex}) (continued)";
                pages.Add(patternPage);
                cursorY = bodyTop + patternHeaderHeight;

                var availRows = Math.Max(0f, CutSheetLayoutConstants.BodyBottom - cursorY - continuationChromeHeight);
                var take = CountFittingRows(placementRowHeights, placedIdx, availRows, ensureAtLeastOne: true);
                patternPage.BarSlices.Add(new BarSlice(bar, placedIdx, take, includeDiagram: false, isContinuation: true, placementRowHeights));
                cursorY += continuationChromeHeight + SumSliceHeight(placementRowHeights, placedIdx, take) + CutSheetLayoutConstants.SectionGap;
                placedIdx += take;
            }
        }

        return pages;
    }

    private static float MeasureSummaryHeight(CutSheetReportModel report, FontSet fonts)
    {
        var lineH = CutSheetLayoutConstants.BodyFontSize * CutSheetLayoutConstants.LineHeightFactor;
        var colWidth = (CutSheetLayoutConstants.ContentWidth - 20f) / 3f;
        var valueWidth = colWidth - 16f;

        var materialLines = WrapKeyValue("Material", report.Material, valueWidth, fonts, out _).Count;
        var profileLines = WrapKeyValue("Profile", report.Profile, valueWidth, fonts, out _).Count;
        var algoLines = WrapKeyValue("Algorithm", $"{report.AlgorithmName} v{report.AlgorithmVersion}", valueWidth, fonts, out _).Count;

        var leftHeight = 20f + (4f * lineH) + ((materialLines + profileLines + algoLines - 3) * lineH) + (4f * lineH);
        var midHeight = 20f + (10f * lineH);
        var rightHeight = 20f + (12f * lineH);

        var maxBoxHeight = Math.Max(leftHeight, Math.Max(midHeight, rightHeight)) + 10f;
        var balanceBannerHeight = 26f;
        return maxBoxHeight + 8f + balanceBannerHeight;
    }

    private static byte[] RenderPdfBytes(
        CutSheetReportModel report,
        IReadOnlyList<CutSheetPagePlan> pages,
        FontSet fonts,
        CancellationToken cancellationToken)
    {
        using var outputStream = new MemoryStream();
        var metadata = new SKDocumentPdfMetadata
        {
            Title = $"Cut Sheet - {report.JobId:D}",
            Author = "CuttingOptimizer",
            Subject = $"1D Cut Sheet ({report.Status} / {report.CommittedTerminationReason})",
            Keywords = "1D cutting stock, cut sheet, vector PDF",
            Creator = "CuttingOptimizer.Infrastructure (SkiaSharp)",
            Producer = "SkiaSharp",
            Creation = report.CommittedAtUtc,
            Modified = report.CommittedAtUtc
        };

        using var document = SKDocument.CreatePdf(outputStream, metadata);
        if (document is null)
        {
            throw new CutSheetRenderingException("SkiaSharp failed to create the PDF document stream.");
        }

        var totalPages = pages.Count;
        for (var i = 0; i < totalPages; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageNumber = i + 1;
            var pagePlan = pages[i];

            var canvas = document.BeginPage(CutSheetLayoutConstants.PageWidth, CutSheetLayoutConstants.PageHeight);
            if (canvas is null)
            {
                throw new CutSheetRenderingException($"SkiaSharp failed to begin PDF page {pageNumber} of {totalPages}.");
            }

            try
            {
                RenderPage(canvas, report, pagePlan, pageNumber, totalPages, fonts);
            }
            finally
            {
                document.EndPage();
            }
        }

        document.Close();
        outputStream.Flush();

        var bytes = outputStream.ToArray();
        if (bytes.Length == 0)
        {
            throw new CutSheetRenderingException("SkiaSharp produced an empty PDF output buffer.");
        }

        return bytes;
    }

    private static void RenderPage(
        SKCanvas canvas,
        CutSheetReportModel report,
        CutSheetPagePlan pagePlan,
        int pageNumber,
        int totalPages,
        FontSet fonts)
    {
        canvas.Clear(CutSheetLayoutConstants.SurfaceWhite);

        DrawHeader(canvas, report, fonts);
        if (report.IsInterrupted)
        {
            DrawInterruptedBanner(canvas, report, fonts);
        }

        var cursorY = CutSheetLayoutConstants.GetBodyTop(report.IsInterrupted);

        if (pagePlan.IncludeSummary)
        {
            cursorY = DrawSummarySection(canvas, report, cursorY, fonts);
            cursorY += CutSheetLayoutConstants.SectionGap;
        }

        for (var i = 0; i < pagePlan.DemandSlices.Count; i++)
        {
            cursorY = DrawDemandTable(canvas, report, pagePlan.DemandSlices[i], cursorY, fonts);
            cursorY += CutSheetLayoutConstants.SectionGap;
        }

        if (pagePlan.PatternHeaderTitle is not null)
        {
            DrawText(
                canvas,
                pagePlan.PatternHeaderTitle,
                CutSheetLayoutConstants.Margin,
                cursorY + CutSheetLayoutConstants.HeadingFontSize,
                fonts.Heading,
                CutSheetLayoutConstants.TextPrimary);
            cursorY += GetPatternHeaderHeight();
        }

        if (pagePlan.IncludeLegend)
        {
            DrawLegend(canvas, cursorY, fonts);
            cursorY += CutSheetLayoutConstants.LegendHeight + CutSheetLayoutConstants.SectionGap;
        }

        for (var i = 0; i < pagePlan.BarSlices.Count; i++)
        {
            cursorY = DrawBarCard(canvas, report, pagePlan.BarSlices[i], cursorY, fonts);
            cursorY += CutSheetLayoutConstants.SectionGap;
        }

        DrawFooter(canvas, report, pageNumber, totalPages, fonts);
    }

    private static void DrawHeader(SKCanvas canvas, CutSheetReportModel report, FontSet fonts)
    {
        var left = CutSheetLayoutConstants.Margin;
        var top = CutSheetLayoutConstants.Margin;
        var right = left + CutSheetLayoutConstants.ContentWidth;

        DrawText(canvas, "1D Cutting Plan Cut Sheet", left, top + 15f, fonts.Title, CutSheetLayoutConstants.TextPrimary);
        DrawText(
            canvas,
            $"Job ID: {report.JobId:D}   |   Schema v{report.SchemaVersion}   |   Committed: {report.CommittedAtUtc:O}",
            left,
            top + 30f,
            fonts.Body,
            CutSheetLayoutConstants.TextSecondary);

        // Status badge with non-color symbol cue.
        var badgeText = report.IsInterrupted
            ? $"[!] {report.Status} ({report.CommittedTerminationReason})"
            : $"[OK] {report.Status} ({report.CommittedTerminationReason})";
        var badgeWidth = Math.Max(150f, fonts.Heading.MeasureText(badgeText) + 20f);
        var badgeRect = new SKRect(right - badgeWidth, top + 4f, right, top + 28f);

        using (var bgPaint = CreateFillPaint(report.IsInterrupted ? CutSheetLayoutConstants.InterruptedBg : CutSheetLayoutConstants.SucceededBadgeBg))
        {
            canvas.DrawRect(badgeRect, bgPaint);
        }

        using (var borderPaint = CreateStrokePaint(
                   report.IsInterrupted ? CutSheetLayoutConstants.InterruptedBorder : CutSheetLayoutConstants.SucceededBadgeBorder,
                   1.2f))
        {
            canvas.DrawRect(badgeRect, borderPaint);
        }

        var textX = badgeRect.Left + (badgeRect.Width - fonts.Heading.MeasureText(badgeText)) / 2f;
        DrawText(
            canvas,
            badgeText,
            textX,
            badgeRect.Top + 15.5f,
            fonts.Heading,
            report.IsInterrupted ? CutSheetLayoutConstants.InterruptedText : CutSheetLayoutConstants.SucceededBadgeText);

        // Bottom rule.
        using var rulePaint = CreateStrokePaint(CutSheetLayoutConstants.BorderStrong, 1.0f);
        canvas.DrawLine(left, top + CutSheetLayoutConstants.HeaderHeight - 2f, right, top + CutSheetLayoutConstants.HeaderHeight - 2f, rulePaint);
    }

    private static void DrawInterruptedBanner(SKCanvas canvas, CutSheetReportModel report, FontSet fonts)
    {
        var left = CutSheetLayoutConstants.Margin;
        var top = CutSheetLayoutConstants.Margin + CutSheetLayoutConstants.HeaderHeight + 3f;
        var rect = new SKRect(left, top, left + CutSheetLayoutConstants.ContentWidth, top + CutSheetLayoutConstants.InterruptedBannerHeight);

        using (var bg = CreateFillPaint(CutSheetLayoutConstants.InterruptedBg))
        {
            canvas.DrawRect(rect, bg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.InterruptedBorder, 1.5f))
        {
            canvas.DrawRect(rect, border);
        }

        var rawText = report.RawSolverTerminationReason.HasValue
            ? report.RawSolverTerminationReason.Value.ToString()
            : "Not reported";
        var line1 = $"[!] INTERRUPTED RESULT — STATUS: {report.Status} — NOT A COMPLETED SUCCESS";
        var line2 = $"Committed winning reason: {report.CommittedTerminationReason}   |   Raw solver stop reason: {rawText}   |   Optimality proven: false";

        DrawText(canvas, line1, rect.Left + 8f, rect.Top + 11f, fonts.Heading, CutSheetLayoutConstants.InterruptedText);
        DrawText(canvas, line2, rect.Left + 8f, rect.Top + 22.5f, fonts.Body, CutSheetLayoutConstants.InterruptedText);
    }

    private static float DrawSummarySection(
        SKCanvas canvas,
        CutSheetReportModel report,
        float startY,
        FontSet fonts)
    {
        var left = CutSheetLayoutConstants.Margin;
        var colGap = 10f;
        var colWidth = (CutSheetLayoutConstants.ContentWidth - (colGap * 2f)) / 3f;
        var unit = report.Unit;
        var unitSymbol = unit.Symbol;
        var s = report.EffectiveSettings;
        var t = report.Totals;
        var lineH = CutSheetLayoutConstants.BodyFontSize * CutSheetLayoutConstants.LineHeightFactor;
        var boxHeight = MeasureSummaryHeight(report, fonts) - 34f;

        // Box 1: Job, Metadata & Termination
        var box1 = new SKRect(left, startY, left + colWidth, startY + boxHeight);
        DrawSummaryBox(canvas, box1, "Job & Termination Metadata", fonts);
        var y1 = box1.Top + 24f;
        y1 = DrawWrappedKeyValue(canvas, box1.Left + 8f, y1, colWidth - 16f, "Material", report.Material, lineH, fonts);
        y1 = DrawWrappedKeyValue(canvas, box1.Left + 8f, y1, colWidth - 16f, "Profile", report.Profile, lineH, fonts);
        y1 = DrawKeyValue(canvas, box1.Left + 8f, y1, "Display unit", $"{unit.Name} ({unitSymbol})", lineH, fonts);
        y1 = DrawWrappedKeyValue(canvas, box1.Left + 8f, y1, colWidth - 16f, "Algorithm", $"{report.AlgorithmName} v{report.AlgorithmVersion}", lineH, fonts);
        y1 = DrawKeyValue(canvas, box1.Left + 8f, y1, "Committed reason", report.CommittedTerminationReason.ToString(), lineH, fonts);
        var rawReason = report.RawSolverTerminationReason.HasValue ? report.RawSolverTerminationReason.Value.ToString() : "Not reported";
        y1 = DrawKeyValue(canvas, box1.Left + 8f, y1, "Raw solver stop", rawReason, lineH, fonts);
        DrawKeyValue(canvas, box1.Left + 8f, y1, "Optimality proven", "false (heuristic plan)", lineH, fonts);

        // Box 2: Effective Settings & Limits
        var box2 = new SKRect(box1.Right + colGap, startY, box1.Right + colGap + colWidth, startY + boxHeight);
        DrawSummaryBox(canvas, box2, "Effective Settings & Execution Limits", fonts);
        var y2 = box2.Top + 24f;
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Stock length", FormatLen(s.StockLength, unitSymbol), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Start / End trim", $"{LengthOperations.Format(s.StartTrim)} / {LengthOperations.Format(s.EndTrim)} {unitSymbol}", lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Usable stock", FormatLen(s.UsableLength, unitSymbol), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Blade width", FormatLen(s.BladeWidth, unitSymbol), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Kerf accounting", s.KerfAccountingMode.ToString(), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Boundary policy", s.BoundaryPolicy.ToString(), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Min reusable remnant", FormatLen(s.MinimumReusableLength, unitSymbol), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Objective", s.Objective.ToString(), lineH, fonts);
        y2 = DrawKeyValue(canvas, box2.Left + 8f, y2, "Max evaluations", report.EffectiveLimits.CandidateEvaluations.ToString("N0", CultureInfo.InvariantCulture), lineH, fonts);
        DrawKeyValue(canvas, box2.Left + 8f, y2, "Max execution time", report.EffectiveLimits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture), lineH, fonts);

        // Box 3: Aggregate Material Totals (formatted from exact long internal units; safe > 10 km)
        var box3 = new SKRect(box2.Right + colGap, startY, left + CutSheetLayoutConstants.ContentWidth, startY + boxHeight);
        DrawSummaryBox(canvas, box3, "Material Totals (exact)", fonts);
        var y3 = box3.Top + 24f;
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Used bars", t.UsedBarCount.ToString(CultureInfo.InvariantCulture), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Total pieces placed", t.TotalPieceCount.ToString(CultureInfo.InvariantCulture), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Total stock", FormatTotal(t.TotalStockInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Start trim total", FormatTotal(t.TotalStartTrimInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "End trim total", FormatTotal(t.TotalEndTrimInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Combined trims", FormatTotal(t.TotalTrimsInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Pieces total", FormatTotal(t.TotalPiecesInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Accounted kerf", FormatTotal(t.TotalAccountedKerfInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Total remaining", FormatTotal(t.TotalRemainingInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Reusable remnants", FormatTotal(t.TotalReusableRemnantInternalUnits, unit), lineH, fonts);
        y3 = DrawKeyValue(canvas, box3.Left + 8f, y3, "Scrap", FormatTotal(t.TotalScrapInternalUnits, unit), lineH, fonts);
        DrawKeyValue(canvas, box3.Left + 8f, y3, "Discarded material", FormatTotal(t.TotalDiscardedInternalUnits, unit), lineH, fonts);

        // Material Balance Verification Band
        var balRect = new SKRect(left, box1.Bottom + 8f, left + CutSheetLayoutConstants.ContentWidth, box1.Bottom + 34f);
        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceSubtle))
        {
            canvas.DrawRect(balRect, bg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderMuted, 0.7f))
        {
            canvas.DrawRect(balRect, border);
        }

        var policyNote = s.KerfAccountingMode == KerfAccountingMode.ActualCut
            && s.BoundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd
                ? "Partial kerf enabled: blade overhang outside usable stock is not charged to stock material; configured blade width remains unchanged."
                : s.KerfAccountingMode == KerfAccountingMode.ActualCut
                    ? "Actual-cut / RequireFullKerf: exact-fit piece equal to remaining usable length charges zero additional kerf."
                    : "ConservativePerPiece: every piece requires full blade width kerf (no exact-fit exemption).";

        var balanceText = $"Material balance: {FormatTotal(t.TotalStockInternalUnits, unit)} = "
            + $"{FormatTotal(t.TotalTrimsInternalUnits, unit)} trims + {FormatTotal(t.TotalPiecesInternalUnits, unit)} pieces + "
            + $"{FormatTotal(t.TotalAccountedKerfInternalUnits, unit)} kerf + {FormatTotal(t.TotalRemainingInternalUnits, unit)} remaining   |   "
            + $"Discarded = trims + kerf + scrap ({FormatTotal(t.TotalDiscardedInternalUnits, unit)})";

        DrawText(canvas, balanceText, balRect.Left + 8f, balRect.Top + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, policyNote, balRect.Left + 8f, balRect.Top + 20.5f, fonts.Small, CutSheetLayoutConstants.TextSecondary);

        return balRect.Bottom;
    }

    private static float DrawDemandTable(
        SKCanvas canvas,
        CutSheetReportModel report,
        DemandSlice slice,
        float startY,
        FontSet fonts)
    {
        var left = CutSheetLayoutConstants.Margin;
        var title = slice.IsContinuation ? "Canonical Demand (continued, ordinal order)" : "Canonical Demand (ordinal line ID order)";
        DrawText(canvas, title, left, startY + CutSheetLayoutConstants.HeadingFontSize, fonts.Heading, CutSheetLayoutConstants.TextPrimary);
        var y = startY + CutSheetLayoutConstants.HeadingFontSize * CutSheetLayoutConstants.LineHeightFactor + 4f;

        var headerRect = new SKRect(left, y, left + CutSheetLayoutConstants.ContentWidth, y + CutSheetLayoutConstants.TableHeaderHeight);
        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceHeader))
        {
            canvas.DrawRect(headerRect, bg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderMuted, 0.7f))
        {
            canvas.DrawRect(headerRect, border);
        }

        var c1 = left + 6f;
        var c2 = left + DemandColLineIdWidth + 6f;
        var c3 = c2 + DemandColLengthWidth;
        var c4 = c3 + DemandColQtyWidth;

        DrawText(canvas, "Line ID", c1, y + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, $"Piece Length ({report.Unit.Symbol})", c2, y + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, "Quantity", c3, y + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, $"Subtotal Length ({report.Unit.Symbol})", c4, y + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        y += CutSheetLayoutConstants.TableHeaderHeight;

        var lineHeight = MeasureSmallTextLineHeight();
        for (var i = 0; i < slice.Count; i++)
        {
            var row = report.Demand[slice.StartIndex + i];
            var lineIdLines = WrapText(row.LineId, fonts.Small, DemandColLineIdTextWidth);
            var rowHeight = MeasureWrappedRowHeight(lineIdLines.Count, CutSheetLayoutConstants.DemandRowHeight);
            var rowRect = new SKRect(left, y, left + CutSheetLayoutConstants.ContentWidth, y + rowHeight);
            if (i % 2 == 1)
            {
                using var zebra = CreateFillPaint(CutSheetLayoutConstants.SurfaceSubtle);
                canvas.DrawRect(rowRect, zebra);
            }

            using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderLight, 0.5f))
            {
                canvas.DrawRect(rowRect, border);
            }

            var subtotalUnits = checked(row.Length.InternalValue * row.Quantity);
            var subtotalText = LengthTotalFormatter.FormatInternalUnits(subtotalUnits, report.Unit);
            for (var lineIdx = 0; lineIdx < lineIdLines.Count; lineIdx++)
            {
                DrawText(canvas, lineIdLines[lineIdx], c1, y + 9.5f + (lineIdx * lineHeight), fonts.Small, CutSheetLayoutConstants.TextPrimary);
            }

            DrawText(canvas, LengthOperations.Format(row.Length), c2, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            DrawText(canvas, row.Quantity.ToString(CultureInfo.InvariantCulture), c3, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            DrawText(canvas, subtotalText, c4, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            y += rowHeight;
        }

        return y;
    }

    private static void DrawLegend(SKCanvas canvas, float startY, FontSet fonts)
    {
        var left = CutSheetLayoutConstants.Margin;
        var rect = new SKRect(left, startY, left + CutSheetLayoutConstants.ContentWidth, startY + CutSheetLayoutConstants.LegendHeight);

        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceSubtle))
        {
            canvas.DrawRect(rect, bg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderLight, 0.6f))
        {
            canvas.DrawRect(rect, border);
        }

        var x = left + 8f;
        var midY = startY + 5f;
        x = DrawLegendSwatch(canvas, x, midY, "Trim (hatched, T)", CutSheetLayoutConstants.TrimFill, CutSheetLayoutConstants.TrimStroke, hatched: true, fonts);
        x = DrawLegendSwatch(canvas, x, midY, "Placed piece", CutSheetLayoutConstants.PieceFillA, CutSheetLayoutConstants.PieceStroke, hatched: false, fonts);
        x = DrawLegendSwatch(canvas, x, midY, "Accounted kerf", CutSheetLayoutConstants.KerfFill, CutSheetLayoutConstants.BorderStrong, hatched: false, fonts);
        x = DrawLegendSwatch(canvas, x, midY, "Blade overhang (partial kerf)", CutSheetLayoutConstants.OverhangFill, CutSheetLayoutConstants.InterruptedBorder, hatched: true, fonts);
        x = DrawLegendSwatch(canvas, x, midY, "Reusable remnant (double border, R)", CutSheetLayoutConstants.RemnantFill, CutSheetLayoutConstants.RemnantStroke, hatched: false, fonts);
        DrawLegendSwatch(canvas, x, midY, "Scrap (hatched, S)", CutSheetLayoutConstants.ScrapFill, CutSheetLayoutConstants.ScrapStroke, hatched: true, fonts);
    }

    private static float DrawLegendSwatch(
        SKCanvas canvas,
        float x,
        float y,
        string label,
        SKColor fill,
        SKColor stroke,
        bool hatched,
        FontSet fonts)
    {
        var swatch = new SKRect(x, y, x + 14f, y + 10f);
        using (var fillPaint = CreateFillPaint(fill))
        {
            canvas.DrawRect(swatch, fillPaint);
        }

        if (hatched)
        {
            DrawHatch(canvas, swatch, stroke, 3.5f);
        }

        using (var strokePaint = CreateStrokePaint(stroke, 0.8f))
        {
            canvas.DrawRect(swatch, strokePaint);
        }

        DrawText(canvas, label, x + 18f, y + 8f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
        return x + 18f + fonts.Small.MeasureText(label) + 16f;
    }

    private static float DrawBarCard(
        SKCanvas canvas,
        CutSheetReportModel report,
        BarSlice slice,
        float startY,
        FontSet fonts)
    {
        var left = CutSheetLayoutConstants.Margin;
        var width = CutSheetLayoutConstants.ContentWidth;
        var bar = slice.Bar;
        var unit = report.Unit.Symbol;

        var placementsHeight = SumSliceHeight(slice.PlacementRowHeights, slice.StartPlacementIndex, slice.Count);
        var hasEnlargedCue = slice.IncludeDiagram && HasEnlargedSegmentCue(bar, BarDiagramWidth);
        var acctLines = new List<string>();
        var accountingHeight = 0f;
        if (slice.IncludeDiagram)
        {
            accountingHeight = MeasureBarAccountingHeight(bar, unit, hasEnlargedCue, fonts, out acctLines);
        }

        var cardHeight = slice.IncludeDiagram
            ? MeasureBarCardChromeHeight(accountingHeight) + placementsHeight
            : CutSheetLayoutConstants.BarCardHeaderHeight
                + CutSheetLayoutConstants.TableHeaderHeight
                + placementsHeight
                + CutSheetLayoutConstants.CardPadding;

        var cardRect = new SKRect(left, startY, left + width, startY + cardHeight);
        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceWhite))
        {
            canvas.DrawRect(cardRect, bg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderMuted, 0.8f))
        {
            canvas.DrawRect(cardRect, border);
        }

        // Bar header band.
        var headerRect = new SKRect(left, startY, left + width, startY + CutSheetLayoutConstants.BarCardHeaderHeight);
        using (var hBg = CreateFillPaint(CutSheetLayoutConstants.SurfaceSubtle))
        {
            canvas.DrawRect(headerRect, hBg);
        }

        using (var hRule = CreateStrokePaint(CutSheetLayoutConstants.BorderLight, 0.6f))
        {
            canvas.DrawLine(headerRect.Left, headerRect.Bottom, headerRect.Right, headerRect.Bottom, hRule);
        }

        var headerTitle = slice.IsContinuation
            ? $"Bar {bar.BarIndex + 1} (index {bar.BarIndex}) — Placements (continued)"
            : $"Bar {bar.BarIndex + 1} (index {bar.BarIndex})   ({bar.Placements.Count} piece(s) placed on {FormatLen(bar.StockLength, unit)} stock)";
        DrawText(canvas, headerTitle, left + 8f, startY + 14.5f, fonts.Heading, CutSheetLayoutConstants.TextPrimary);

        var remainderLabel = bar.ReusableRemnantLength.InternalValue > 0
            ? $"Remnant [R]: {FormatLen(bar.ReusableRemnantLength, unit)}"
            : bar.ScrapLength.InternalValue > 0
                ? $"Scrap [S]: {FormatLen(bar.ScrapLength, unit)}"
                : "Remainder: 0";
        var rightSummary = $"Pieces: {FormatLen(bar.PiecesLength, unit)}  |  Kerf: {FormatLen(bar.AccountedKerf, unit)}  |  {remainderLabel}";
        var rightW = fonts.SmallBold.MeasureText(rightSummary);
        DrawText(canvas, rightSummary, cardRect.Right - rightW - 8f, startY + 14f, fonts.SmallBold, CutSheetLayoutConstants.TextSecondary);

        var y = headerRect.Bottom;
        if (slice.IncludeDiagram)
        {
            y += CutSheetLayoutConstants.BarDiagramTopGap;
            DrawBarDiagram(canvas, bar, report.Unit, BarDiagramLeft, y, BarDiagramWidth, CutSheetLayoutConstants.BarDiagramHeight, fonts);
            y += CutSheetLayoutConstants.BarDiagramHeight + CutSheetLayoutConstants.BarDiagramBottomGap;

            var lineHeight = MeasureSmallTextLineHeight();
            for (var lineIdx = 0; lineIdx < acctLines.Count; lineIdx++)
            {
                DrawText(canvas, acctLines[lineIdx], left + 8f, y + 8.5f + (lineIdx * lineHeight), fonts.Small, CutSheetLayoutConstants.TextSecondary);
            }

            y += accountingHeight + 4f;
        }

        // Per-bar placement table (ensures narrow pieces & kerf are never lost or clipped).
        DrawPlacementTable(canvas, bar, slice, report.Unit, left + 8f, y, width - 16f, fonts);

        return cardRect.Bottom;
    }

    private static void DrawBarDiagram(
        SKCanvas canvas,
        CutSheetBar bar,
        LengthUnit unit,
        float x,
        float y,
        float totalDrawWidth,
        float height,
        FontSet fonts)
    {
        var stockTotal = bar.StockLength.InternalValue;

        var outerRect = new SKRect(x, y, x + totalDrawWidth, y + height);
        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceWhite))
        {
            canvas.DrawRect(outerRect, bg);
        }

        long cumulative = 0;

        // Start trim segment.
        if (bar.StartTrim.InternalValue > 0)
        {
            var trimStart = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
            cumulative += bar.StartTrim.InternalValue;
            var trimEnd = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
            var trimRect = new SKRect(trimStart, y, trimEnd, y + height);
            if (trimRect.Width > 0f)
            {
                DrawTrimSegment(canvas, trimRect, "T", fonts);
            }

            if (trimRect.Width < CutSheetLayoutConstants.MinVisibleSegmentWidth)
            {
                DrawEnlargedSegmentCue(canvas, outerRect, (trimStart + trimEnd) / 2f, CutSheetLayoutConstants.MinVisibleSegmentWidth, CutSheetLayoutConstants.TrimStroke);
            }
        }

        // Pieces and accounted kerf.
        var hasOverhang = false;
        var hasExactFit = false;
        for (var i = 0; i < bar.Placements.Count; i++)
        {
            var p = bar.Placements[i];
            var pieceStart = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
            cumulative += p.Length.InternalValue;
            var pieceEnd = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
            var pieceRect = new SKRect(pieceStart, y, pieceEnd, y + height);
            var fill = i % 2 == 0 ? CutSheetLayoutConstants.PieceFillA : CutSheetLayoutConstants.PieceFillB;

            if (pieceRect.Width > 0f)
            {
                using (var fillPaint = CreateFillPaint(fill))
                {
                    canvas.DrawRect(pieceRect, fillPaint);
                }

                using (var strokePaint = CreateStrokePaint(CutSheetLayoutConstants.PieceStroke, 0.8f))
                {
                    canvas.DrawRect(pieceRect, strokePaint);
                }

                DrawPieceLabelInside(canvas, pieceRect, p, fonts);
            }

            if (pieceRect.Width < CutSheetLayoutConstants.MinVisibleSegmentWidth)
            {
                DrawEnlargedSegmentCue(canvas, outerRect, (pieceStart + pieceEnd) / 2f, CutSheetLayoutConstants.MinVisibleSegmentWidth, CutSheetLayoutConstants.PieceStroke);
            }

            if (p.AccountedKerf.InternalValue > 0)
            {
                var kerfStart = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
                cumulative += p.AccountedKerf.InternalValue;
                var kerfEnd = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
                var kerfRect = new SKRect(kerfStart, y, kerfEnd, y + height);
                if (kerfRect.Width > 0f)
                {
                    using (var kerfPaint = CreateFillPaint(CutSheetLayoutConstants.KerfFill))
                    {
                        canvas.DrawRect(kerfRect, kerfPaint);
                    }
                }

                if (kerfRect.Width < CutSheetLayoutConstants.MinVisibleKerfWidth)
                {
                    DrawEnlargedSegmentCue(canvas, outerRect, (kerfStart + kerfEnd) / 2f, CutSheetLayoutConstants.MinVisibleKerfWidth, CutSheetLayoutConstants.KerfFill);
                }
            }

            if (p.IsExactFitZeroKerf)
            {
                hasExactFit = true;
            }

            if (p.IsPartialKerfOverhang)
            {
                hasOverhang = true;
            }
        }

        // Remainder segment (reusable remnant or scrap) derived from cumulative physical lengths.
        var usableRightEdge = PhysicalBoundaryX(x, totalDrawWidth, stockTotal - bar.EndTrim.InternalValue, stockTotal);
        if (bar.RemainingLength.InternalValue > 0)
        {
            var remStart = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
            cumulative += bar.RemainingLength.InternalValue;
            var remEnd = PhysicalBoundaryX(x, totalDrawWidth, cumulative, stockTotal);
            var remRect = new SKRect(remStart, y, remEnd, y + height);
            var isReusable = bar.ReusableRemnantLength.InternalValue > 0;
            var strokeColor = isReusable ? CutSheetLayoutConstants.RemnantStroke : CutSheetLayoutConstants.ScrapStroke;

            if (remRect.Width > 0f)
            {
                using (var fill = CreateFillPaint(isReusable ? CutSheetLayoutConstants.RemnantFill : CutSheetLayoutConstants.ScrapFill))
                {
                    canvas.DrawRect(remRect, fill);
                }

                if (!isReusable)
                {
                    DrawHatch(canvas, remRect, strokeColor, 5f);
                }

                using (var stroke = CreateStrokePaint(strokeColor, 0.9f))
                {
                    canvas.DrawRect(remRect, stroke);
                    if (isReusable && remRect.Width > 6f && remRect.Height > 6f)
                    {
                        canvas.DrawRect(new SKRect(remRect.Left + 2f, remRect.Top + 2f, remRect.Right - 2f, remRect.Bottom - 2f), stroke);
                    }
                }

                var cue = isReusable ? $"R {LengthOperations.Format(bar.ReusableRemnantLength)}" : $"S {LengthOperations.Format(bar.ScrapLength)}";
                if (remRect.Width >= fonts.SmallBold.MeasureText(cue) + (LabelPadding * 2f))
                {
                    var tx = remRect.Left + (remRect.Width - fonts.SmallBold.MeasureText(cue)) / 2f;
                    DrawText(canvas, cue, tx, remRect.MidY + 2.5f, fonts.SmallBold, strokeColor);
                }
            }

            if (remRect.Width < CutSheetLayoutConstants.MinVisibleSegmentWidth)
            {
                DrawEnlargedSegmentCue(canvas, outerRect, (remStart + remEnd) / 2f, CutSheetLayoutConstants.MinVisibleSegmentWidth, strokeColor);
            }
        }

        // End trim segment (drawn before boundary cues so exact-fit and overhang markers stay visible).
        if (bar.EndTrim.InternalValue > 0 && outerRect.Right >= usableRightEdge)
        {
            var endTrimRect = new SKRect(usableRightEdge, y, outerRect.Right, y + height);
            if (endTrimRect.Width > 0f)
            {
                DrawTrimSegment(canvas, endTrimRect, "T", fonts);
            }

            if (endTrimRect.Width < CutSheetLayoutConstants.MinVisibleSegmentWidth)
            {
                DrawEnlargedSegmentCue(canvas, outerRect, (usableRightEdge + outerRect.Right) / 2f, CutSheetLayoutConstants.MinVisibleSegmentWidth, CutSheetLayoutConstants.TrimStroke);
            }
        }

        // Exact-fit zero-kerf dashed boundary cue.
        if (hasExactFit)
        {
            using var dashPaint = CreateStrokePaint(CutSheetLayoutConstants.SucceededBadgeBorder, 1.4f);
            dashPaint.PathEffect = SKPathEffect.CreateDash([3f, 2f], 0f);
            canvas.DrawLine(usableRightEdge, y - 3f, usableRightEdge, y + height + 3f, dashPaint);
        }

        // Partial-kerf blade overhang indicator past the usable boundary.
        if (hasOverhang)
        {
            var ohRect = new SKRect(usableRightEdge, y + 2f, usableRightEdge + CutSheetLayoutConstants.OverhangIndicatorWidth, y + height - 2f);
            using (var fill = CreateFillPaint(CutSheetLayoutConstants.OverhangFill))
            {
                canvas.DrawRect(ohRect, fill);
            }

            DrawHatch(canvas, ohRect, CutSheetLayoutConstants.SurfaceWhite, 3f);
            using (var stroke = CreateStrokePaint(CutSheetLayoutConstants.InterruptedBorder, 0.8f))
            {
                canvas.DrawRect(ohRect, stroke);
            }
        }

        // Outer border drawn cleanly on top.
        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderStrong, 1.0f))
        {
            canvas.DrawRect(outerRect, border);
        }
    }

    private static void DrawTrimSegment(SKCanvas canvas, SKRect rect, string cue, FontSet fonts)
    {
        using (var fill = CreateFillPaint(CutSheetLayoutConstants.TrimFill))
        {
            canvas.DrawRect(rect, fill);
        }

        DrawHatch(canvas, rect, CutSheetLayoutConstants.TrimStroke, 4f);

        using (var stroke = CreateStrokePaint(CutSheetLayoutConstants.TrimStroke, 0.8f))
        {
            canvas.DrawRect(rect, stroke);
        }

        if (rect.Width >= fonts.SmallBold.MeasureText(cue) + 4f)
        {
            var tx = rect.Left + (rect.Width - fonts.SmallBold.MeasureText(cue)) / 2f;
            DrawText(canvas, cue, tx, rect.MidY + 2.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        }
    }

    private static void DrawPieceLabelInside(SKCanvas canvas, SKRect pieceRect, CutSheetPlacedPiece piece, FontSet fonts)
    {
        var fullLabel = $"{piece.LineId}#{piece.InstanceIndex} ({LengthOperations.Format(piece.Length)})";
        if (pieceRect.Width >= fonts.SmallBold.MeasureText(fullLabel) + (LabelPadding * 2f))
        {
            var tx = pieceRect.Left + (pieceRect.Width - fonts.SmallBold.MeasureText(fullLabel)) / 2f;
            DrawText(canvas, fullLabel, tx, pieceRect.MidY + 2.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
            return;
        }

        var seqLabel = $"#{piece.SequenceNumber}";
        if (pieceRect.Width >= fonts.SmallBold.MeasureText(seqLabel) + 4f)
        {
            var tx = pieceRect.Left + (pieceRect.Width - fonts.SmallBold.MeasureText(seqLabel)) / 2f;
            DrawText(canvas, seqLabel, tx, pieceRect.MidY + 2.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        }
    }

    private static void DrawPlacementTable(
        SKCanvas canvas,
        CutSheetBar bar,
        BarSlice slice,
        LengthUnit unit,
        float left,
        float startY,
        float width,
        FontSet fonts)
    {
        var colSeq = left + 4f;
        var colLine = left + PlacementColLineIdOffset;
        var colInst = left + PlacementColInstOffset;
        var colLen = left + 325f;
        var colKerf = left + 430f;
        var colNote = left + 535f;

        var hRect = new SKRect(left, startY, left + width, startY + CutSheetLayoutConstants.TableHeaderHeight);
        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceHeader))
        {
            canvas.DrawRect(hRect, bg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderMuted, 0.5f))
        {
            canvas.DrawRect(hRect, border);
        }

        DrawText(canvas, "Seq", colSeq, startY + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, "Line ID", colLine, startY + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, "Inst", colInst, startY + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, $"Piece ({unit.Symbol})", colLen, startY + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, $"Kerf ({unit.Symbol})", colKerf, startY + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
        DrawText(canvas, "Boundary / Kerf Note", colNote, startY + 10.5f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);

        var lineHeight = MeasureSmallTextLineHeight();
        var y = startY + CutSheetLayoutConstants.TableHeaderHeight;
        for (var i = 0; i < slice.Count; i++)
        {
            var p = bar.Placements[slice.StartPlacementIndex + i];
            var lineIdLines = WrapText(p.LineId, fonts.Small, PlacementColLineIdTextWidth);
            var rowHeight = MeasureWrappedRowHeight(lineIdLines.Count, CutSheetLayoutConstants.TableRowHeight);
            var rRect = new SKRect(left, y, left + width, y + rowHeight);
            if (i % 2 == 1)
            {
                using var zebra = CreateFillPaint(CutSheetLayoutConstants.SurfaceSubtle);
                canvas.DrawRect(rRect, zebra);
            }

            using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderLight, 0.4f))
            {
                canvas.DrawRect(rRect, border);
            }

            var note = p.IsExactFitZeroKerf
                ? "Exact fit (0 kerf, ActualCut)"
                : p.IsPartialKerfOverhang
                    ? $"Partial kerf overhang: {FormatLen(p.BladeOverhangLength, unit.Symbol)} beyond stock end"
                    : "Full kerf / standard cut";

            DrawText(canvas, $"#{p.SequenceNumber}", colSeq, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            for (var lineIdx = 0; lineIdx < lineIdLines.Count; lineIdx++)
            {
                DrawText(canvas, lineIdLines[lineIdx], colLine, y + 9.5f + (lineIdx * lineHeight), fonts.Small, CutSheetLayoutConstants.TextPrimary);
            }

            DrawText(canvas, p.InstanceIndex.ToString(CultureInfo.InvariantCulture), colInst, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            DrawText(canvas, LengthOperations.Format(p.Length), colLen, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            DrawText(canvas, LengthOperations.Format(p.AccountedKerf), colKerf, y + 9.5f, fonts.Small, CutSheetLayoutConstants.TextPrimary);
            DrawText(canvas, note, colNote, y + 9.5f, fonts.Small, p.IsPartialKerfOverhang ? CutSheetLayoutConstants.InterruptedText : CutSheetLayoutConstants.TextSecondary);
            y += rowHeight;
        }
    }

    private static void DrawFooter(
        SKCanvas canvas,
        CutSheetReportModel report,
        int pageNumber,
        int totalPages,
        FontSet fonts)
    {
        const float footerGap = 12f;
        var left = CutSheetLayoutConstants.Margin;
        var right = left + CutSheetLayoutConstants.ContentWidth;
        var top = CutSheetLayoutConstants.PageHeight - CutSheetLayoutConstants.Margin - CutSheetLayoutConstants.FooterHeight;

        using var rulePaint = CreateStrokePaint(CutSheetLayoutConstants.BorderLight, 0.8f);
        canvas.DrawLine(left, top + 4f, right, top + 4f, rulePaint);

        var rightText = $"Page {pageNumber} of {totalPages}";
        var rightW = fonts.SmallBold.MeasureText(rightText);
        var rightX = right - rightW;
        var maxLeftWidth = Math.Max(0f, rightX - left - footerGap);

        var leftText = BuildBoundedFooterLeftText(report, fonts.Small, maxLeftWidth);
        DrawText(canvas, leftText, left, top + 16f, fonts.Small, CutSheetLayoutConstants.TextSecondary);
        DrawText(canvas, rightText, rightX, top + 16f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
    }

    private static string BuildBoundedFooterLeftText(CutSheetReportModel report, SKFont font, float maxWidth)
    {
        const string prefix = "Algorithm: ";
        const string suffix = "   |   Optimality proven: false (heuristic plan)   |   Font: IBM Plex Sans (OFL-1.1)";
        var algoText = $"{report.AlgorithmName} v{report.AlgorithmVersion}";
        var fullText = prefix + algoText + suffix;
        if (font.MeasureText(fullText) <= maxWidth)
        {
            return fullText;
        }

        var ellipsis = font.ContainsGlyph('\u2026') ? "\u2026" : "...";
        var maxAlgoWidth = maxWidth - font.MeasureText(prefix + suffix);
        if (maxAlgoWidth > 0f)
        {
            var shortenedAlgo = TruncateWithEllipsis(algoText, font, maxAlgoWidth, ellipsis);
            return prefix + shortenedAlgo + suffix;
        }

        return TruncateWithEllipsis(fullText, font, maxWidth, ellipsis);
    }

    private static string TruncateWithEllipsis(string text, SKFont font, float maxWidth, string ellipsis)
    {
        if (maxWidth <= 0f || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var ellipsisWidth = font.MeasureText(ellipsis);
        if (ellipsisWidth > maxWidth)
        {
            return string.Empty;
        }

        var bestLength = 0;
        var index = 0;
        while (index < text.Length)
        {
            var step = char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
                ? 2
                : 1;
            var candidateLength = index + step;
            var candidate = text[..candidateLength] + ellipsis;
            if (font.MeasureText(candidate) > maxWidth)
            {
                break;
            }

            bestLength = candidateLength;
            index = candidateLength;
        }

        return text[..bestLength] + ellipsis;
    }

    private static void DrawSummaryBox(SKCanvas canvas, SKRect rect, string title, FontSet fonts)
    {
        using (var bg = CreateFillPaint(CutSheetLayoutConstants.SurfaceWhite))
        {
            canvas.DrawRect(rect, bg);
        }

        var header = new SKRect(rect.Left, rect.Top, rect.Right, rect.Top + 16f);
        using (var hBg = CreateFillPaint(CutSheetLayoutConstants.SurfaceHeader))
        {
            canvas.DrawRect(header, hBg);
        }

        using (var border = CreateStrokePaint(CutSheetLayoutConstants.BorderMuted, 0.7f))
        {
            canvas.DrawRect(rect, border);
            canvas.DrawLine(header.Left, header.Bottom, header.Right, header.Bottom, border);
        }

        DrawText(canvas, title, rect.Left + 8f, rect.Top + 11.2f, fonts.SmallBold, CutSheetLayoutConstants.TextPrimary);
    }

    private static float DrawKeyValue(
        SKCanvas canvas,
        float x,
        float y,
        string key,
        string value,
        float lineHeight,
        FontSet fonts)
    {
        var label = $"{key}: ";
        DrawText(canvas, label, x, y, fonts.BodyBold, CutSheetLayoutConstants.TextSecondary);
        var labelW = fonts.BodyBold.MeasureText(label);
        DrawText(canvas, value, x + labelW, y, fonts.Body, CutSheetLayoutConstants.TextPrimary);
        return y + lineHeight;
    }

    private static float DrawWrappedKeyValue(
        SKCanvas canvas,
        float x,
        float y,
        float maxWidth,
        string key,
        string value,
        float lineHeight,
        FontSet fonts)
    {
        var label = $"{key}: ";
        DrawText(canvas, label, x, y, fonts.BodyBold, CutSheetLayoutConstants.TextSecondary);
        var lines = WrapKeyValue(key, value, maxWidth, fonts, out var labelW);
        DrawText(canvas, lines[0], x + labelW, y, fonts.Body, CutSheetLayoutConstants.TextPrimary);
        var cursorY = y + lineHeight;
        for (var i = 1; i < lines.Count; i++)
        {
            DrawText(canvas, lines[i], x + 8f, cursorY, fonts.Body, CutSheetLayoutConstants.TextPrimary);
            cursorY += lineHeight;
        }

        return cursorY;
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            lines.Add(string.Empty);
            return lines;
        }

        var current = string.Empty;
        var index = 0;
        while (index < text.Length)
        {
            var nextCharLen = char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
                ? 2
                : 1;
            var chunk = text.Substring(index, nextCharLen);
            var candidate = current + chunk;
            if (current.Length > 0 && font.MeasureText(candidate) > maxWidth)
            {
                lines.Add(current);
                current = chunk;
            }
            else
            {
                current = candidate;
            }

            index += nextCharLen;
        }

        if (current.Length > 0)
        {
            lines.Add(current);
        }

        return lines;
    }

    private static void DrawHatch(SKCanvas canvas, SKRect rect, SKColor color, float step)
    {
        canvas.Save();
        canvas.ClipRect(rect);
        using var paint = CreateStrokePaint(color, 0.45f);
        paint.Color = color.WithAlpha(130);
        for (var startX = rect.Left - rect.Height; startX < rect.Right; startX += step)
        {
            canvas.DrawLine(startX, rect.Bottom, startX + rect.Height, rect.Top, paint);
        }

        canvas.Restore();
    }

    private static void DrawText(SKCanvas canvas, string text, float x, float y, SKFont font, SKColor color)
    {
        using var paint = CreateFillPaint(color);
        canvas.DrawText(text, x, y, SKTextAlign.Left, font, paint);
    }

    private static SKPaint CreateFillPaint(SKColor color)
    {
        return new SKPaint
        {
            Color = color,
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };
    }

    private static SKPaint CreateStrokePaint(SKColor color, float strokeWidth)
    {
        return new SKPaint
        {
            Color = color,
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth
        };
    }

    private static string FormatLen(Length length, string unitSymbol)
    {
        return $"{LengthOperations.Format(length)} {unitSymbol}";
    }

    private static string FormatTotal(long internalUnits, LengthUnit unit)
    {
        return $"{LengthTotalFormatter.FormatInternalUnits(internalUnits, unit)} {unit.Symbol}";
    }

    private static float GetPatternHeaderHeight()
    {
        return CutSheetLayoutConstants.HeadingFontSize * CutSheetLayoutConstants.LineHeightFactor + 4f;
    }

    private static float MeasureSmallTextLineHeight()
    {
        return CutSheetLayoutConstants.SmallFontSize * CutSheetLayoutConstants.LineHeightFactor;
    }

    private static float MeasureWrappedRowHeight(int lineCount, float minRowHeight)
    {
        var lineHeight = MeasureSmallTextLineHeight();
        var verticalPadding = Math.Max(4f, minRowHeight - lineHeight);
        return Math.Max(minRowHeight, (lineCount * lineHeight) + verticalPadding);
    }

    private static float[] MeasureDemandRowHeights(CutSheetReportModel report, FontSet fonts)
    {
        var heights = new float[report.Demand.Count];
        for (var i = 0; i < report.Demand.Count; i++)
        {
            var lines = WrapText(report.Demand[i].LineId, fonts.Small, DemandColLineIdTextWidth);
            heights[i] = MeasureWrappedRowHeight(lines.Count, CutSheetLayoutConstants.DemandRowHeight);
        }

        return heights;
    }

    private static float[] MeasureBarPlacementRowHeights(CutSheetBar bar, FontSet fonts)
    {
        var heights = new float[bar.Placements.Count];
        for (var i = 0; i < bar.Placements.Count; i++)
        {
            var lines = WrapText(bar.Placements[i].LineId, fonts.Small, PlacementColLineIdTextWidth);
            heights[i] = MeasureWrappedRowHeight(lines.Count, CutSheetLayoutConstants.TableRowHeight);
        }

        return heights;
    }

    private static float SumSliceHeight(IReadOnlyList<float> rowHeights, int startIndex, int count)
    {
        var total = 0f;
        for (var i = 0; i < count; i++)
        {
            total += rowHeights[startIndex + i];
        }

        return total;
    }

    private static int CountFittingRows(IReadOnlyList<float> rowHeights, int startIndex, float availableHeight, bool ensureAtLeastOne)
    {
        var count = 0;
        var used = 0f;
        while (startIndex + count < rowHeights.Count)
        {
            var nextHeight = rowHeights[startIndex + count];
            if (used + nextHeight > availableHeight)
            {
                break;
            }

            used += nextHeight;
            count++;
        }

        if (ensureAtLeastOne && count == 0 && startIndex < rowHeights.Count)
        {
            return 1;
        }

        return count;
    }

    private static float PhysicalBoundaryX(float originX, float totalDrawWidth, long cumulativeInternalUnits, long stockInternalUnits)
    {
        if (stockInternalUnits <= 0)
        {
            return originX;
        }

        var fraction = Math.Clamp((double)cumulativeInternalUnits / stockInternalUnits, 0d, 1d);
        return originX + (float)(fraction * totalDrawWidth);
    }

    private static void DrawEnlargedSegmentCue(SKCanvas canvas, SKRect outerRect, float centerX, float minWidth, SKColor color)
    {
        // Enlarged tick sits below the physical bar so it stays visible without moving segment boundaries.
        var half = minWidth / 2f;
        var cueLeft = Math.Clamp(centerX - half, outerRect.Left, Math.Max(outerRect.Left, outerRect.Right - minWidth));
        var cueRight = Math.Min(outerRect.Right, cueLeft + minWidth);
        var cueRect = new SKRect(cueLeft, outerRect.Bottom + 1f, cueRight, outerRect.Bottom + 4f);
        using var cuePaint = CreateFillPaint(color);
        canvas.DrawRect(cueRect, cuePaint);
    }

    private static bool HasEnlargedSegmentCue(CutSheetBar bar, float totalDrawWidth)
    {
        var stockTotal = bar.StockLength.InternalValue;
        if (stockTotal <= 0)
        {
            return false;
        }

        long cumulative = 0;
        if (bar.StartTrim.InternalValue > 0
            && IsSegmentBelowMinWidth(totalDrawWidth, ref cumulative, bar.StartTrim.InternalValue, stockTotal, CutSheetLayoutConstants.MinVisibleSegmentWidth))
        {
            return true;
        }

        for (var i = 0; i < bar.Placements.Count; i++)
        {
            var p = bar.Placements[i];
            if (IsSegmentBelowMinWidth(totalDrawWidth, ref cumulative, p.Length.InternalValue, stockTotal, CutSheetLayoutConstants.MinVisibleSegmentWidth))
            {
                return true;
            }

            if (p.AccountedKerf.InternalValue > 0
                && IsSegmentBelowMinWidth(totalDrawWidth, ref cumulative, p.AccountedKerf.InternalValue, stockTotal, CutSheetLayoutConstants.MinVisibleKerfWidth))
            {
                return true;
            }
        }

        if (bar.RemainingLength.InternalValue > 0
            && IsSegmentBelowMinWidth(totalDrawWidth, ref cumulative, bar.RemainingLength.InternalValue, stockTotal, CutSheetLayoutConstants.MinVisibleSegmentWidth))
        {
            return true;
        }

        if (bar.EndTrim.InternalValue > 0)
        {
            var usableRightEdge = PhysicalBoundaryX(BarDiagramLeft, totalDrawWidth, stockTotal - bar.EndTrim.InternalValue, stockTotal);
            if (BarDiagramLeft + totalDrawWidth - usableRightEdge < CutSheetLayoutConstants.MinVisibleSegmentWidth)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSegmentBelowMinWidth(
        float totalDrawWidth,
        ref long cumulative,
        long segmentLength,
        long stockTotal,
        float minWidth)
    {
        var segStart = PhysicalBoundaryX(BarDiagramLeft, totalDrawWidth, cumulative, stockTotal);
        cumulative += segmentLength;
        var segEnd = PhysicalBoundaryX(BarDiagramLeft, totalDrawWidth, cumulative, stockTotal);
        return (segEnd - segStart) < minWidth;
    }

    private static List<string> BuildBarAccountingTerms(CutSheetBar bar, string unit, bool hasEnlargedCue)
    {
        var terms = new List<string>
        {
            $"Stock: {FormatLen(bar.StockLength, unit)}",
            $"  =  StartTrim {FormatLen(bar.StartTrim, unit)}",
            $"  +  EndTrim {FormatLen(bar.EndTrim, unit)}",
            $"  +  Pieces {FormatLen(bar.PiecesLength, unit)}",
            $"  +  AccountedKerf {FormatLen(bar.AccountedKerf, unit)}",
            $"  +  Remaining {FormatLen(bar.RemainingLength, unit)}",
            $"  |  Usable: {FormatLen(bar.UsableLength, unit)}",
            $"  |  Discarded: {FormatLen(bar.DiscardedLength, unit)}",
        };
        if (hasEnlargedCue)
        {
            terms.Add("  |  * Enlarged cue(s) not to scale");
        }

        return terms;
    }

    private static List<string> WrapTerms(IReadOnlyList<string> terms, SKFont font, float maxWidth)
    {
        // Break only between terms so a length is never split across lines and misread.
        var lines = new List<string>();
        var current = string.Empty;
        foreach (var term in terms)
        {
            if (current.Length > 0 && font.MeasureText(current + term) > maxWidth)
            {
                lines.Add(current);
                current = term.TrimStart();
            }
            else
            {
                current += term;
            }
        }

        lines.Add(current);
        return lines;
    }

    private static float MeasureBarAccountingHeight(
        CutSheetBar bar,
        string unit,
        bool hasEnlargedCue,
        FontSet fonts,
        out List<string> wrappedLines)
    {
        wrappedLines = WrapTerms(BuildBarAccountingTerms(bar, unit, hasEnlargedCue), fonts.Small, BarAccountingTextWidth);
        if (wrappedLines.Count <= 1)
        {
            return CutSheetLayoutConstants.BarAccountingLineHeight;
        }

        var lineHeight = MeasureSmallTextLineHeight();
        var verticalPadding = Math.Max(0f, CutSheetLayoutConstants.BarAccountingLineHeight - lineHeight);
        return (wrappedLines.Count * lineHeight) + verticalPadding;
    }

    private static float MeasureBarCardChromeHeight(float accountingHeight)
    {
        return CutSheetLayoutConstants.BarCardHeaderHeight
            + CutSheetLayoutConstants.BarDiagramTopGap
            + CutSheetLayoutConstants.BarDiagramHeight
            + CutSheetLayoutConstants.BarDiagramBottomGap
            + accountingHeight
            + 4f
            + CutSheetLayoutConstants.TableHeaderHeight
            + CutSheetLayoutConstants.CardPadding;
    }

    private static List<string> WrapKeyValue(
        string key,
        string value,
        float maxWidth,
        FontSet fonts,
        out float labelWidth)
    {
        labelWidth = fonts.BodyBold.MeasureText($"{key}: ");
        return WrapText(value, fonts.Body, Math.Max(40f, maxWidth - labelWidth));
    }

    private sealed class FontSet : IDisposable
    {
        public FontSet(BundledFontProvider provider)
        {
            Title = new SKFont(provider.Bold, CutSheetLayoutConstants.TitleFontSize) { Edging = SKFontEdging.Antialias };
            Heading = new SKFont(provider.Bold, CutSheetLayoutConstants.HeadingFontSize) { Edging = SKFontEdging.Antialias };
            Body = new SKFont(provider.Regular, CutSheetLayoutConstants.BodyFontSize) { Edging = SKFontEdging.Antialias };
            BodyBold = new SKFont(provider.Bold, CutSheetLayoutConstants.BodyFontSize) { Edging = SKFontEdging.Antialias };
            Small = new SKFont(provider.Regular, CutSheetLayoutConstants.SmallFontSize) { Edging = SKFontEdging.Antialias };
            SmallBold = new SKFont(provider.Bold, CutSheetLayoutConstants.SmallFontSize) { Edging = SKFontEdging.Antialias };
        }

        public SKFont Title { get; }
        public SKFont Heading { get; }
        public SKFont Body { get; }
        public SKFont BodyBold { get; }
        public SKFont Small { get; }
        public SKFont SmallBold { get; }

        public void Dispose()
        {
            Title.Dispose();
            Heading.Dispose();
            Body.Dispose();
            BodyBold.Dispose();
            Small.Dispose();
            SmallBold.Dispose();
        }
    }

    private sealed class CutSheetPagePlan
    {
        public bool IncludeSummary { get; set; }
        public bool IncludeLegend { get; set; }
        public string? PatternHeaderTitle { get; set; }
        public List<DemandSlice> DemandSlices { get; } = new List<DemandSlice>();
        public List<BarSlice> BarSlices { get; } = new List<BarSlice>();
    }

    private sealed class DemandSlice
    {
        public DemandSlice(int startIndex, int count, bool isContinuation)
        {
            StartIndex = startIndex;
            Count = count;
            IsContinuation = isContinuation;
        }

        public int StartIndex { get; }
        public int Count { get; }
        public bool IsContinuation { get; }
    }

    private sealed class BarSlice
    {
        public BarSlice(
            CutSheetBar bar,
            int startPlacementIndex,
            int count,
            bool includeDiagram,
            bool isContinuation,
            IReadOnlyList<float> placementRowHeights)
        {
            Bar = bar;
            StartPlacementIndex = startPlacementIndex;
            Count = count;
            IncludeDiagram = includeDiagram;
            IsContinuation = isContinuation;
            PlacementRowHeights = placementRowHeights;
        }

        public CutSheetBar Bar { get; }
        public int StartPlacementIndex { get; }
        public int Count { get; }
        public bool IncludeDiagram { get; }
        public bool IsContinuation { get; }
        public IReadOnlyList<float> PlacementRowHeights { get; }
    }
}
