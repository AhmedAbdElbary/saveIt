using SkiaSharp;

namespace CuttingOptimizer.Infrastructure.Reporting;

/// <summary>Page geometry, typography scale, and Carbon-aligned high-contrast palette for A4 landscape cut sheets.</summary>
internal static class CutSheetLayoutConstants
{
    // A4 Landscape in PDF points (1 pt = 1/72 inch).
    public const float PageWidth = 842f;
    public const float PageHeight = 595f;
    public const float Margin = 36f;
    public const float ContentWidth = PageWidth - (Margin * 2f); // 770 pt

    public const float HeaderHeight = 40f;
    public const float InterruptedBannerHeight = 28f;
    public const float FooterHeight = 24f;
    public const float SectionGap = 10f;
    public const float CardPadding = 8f;

    public const float BodyBottom = PageHeight - Margin - FooterHeight;

    // Typography sizes (pt) for embedded IBM Plex Sans.
    public const float TitleFontSize = 14f;
    public const float HeadingFontSize = 9.5f;
    public const float BodyFontSize = 7.5f;
    public const float SmallFontSize = 6.5f;
    public const float LineHeightFactor = 1.32f;

    // Bar diagram and table layout metrics (pt).
    public const float BarCardHeaderHeight = 22f;
    public const float BarDiagramHeight = 32f;
    public const float BarDiagramTopGap = 6f;
    public const float BarDiagramBottomGap = 8f;
    public const float BarAccountingLineHeight = 12f;
    public const float TableHeaderHeight = 15f;
    public const float TableRowHeight = 13.5f;
    public const float DemandRowHeight = 13.5f;
    public const float LegendHeight = 20f;
    public const float OverhangIndicatorWidth = 6f;
    public const float MinVisibleKerfWidth = 1.4f;
    public const float MinVisibleSegmentWidth = 1.2f;

    // Carbon-inspired grayscale & accessible accent palette.
    public static readonly SKColor TextPrimary = SKColor.Parse("#161616");
    public static readonly SKColor TextSecondary = SKColor.Parse("#525252");
    public static readonly SKColor SurfaceWhite = SKColor.Parse("#FFFFFF");
    public static readonly SKColor SurfaceSubtle = SKColor.Parse("#F4F4F4");
    public static readonly SKColor SurfaceHeader = SKColor.Parse("#E0E0E0");
    public static readonly SKColor BorderStrong = SKColor.Parse("#161616");
    public static readonly SKColor BorderMuted = SKColor.Parse("#8D8D8D");
    public static readonly SKColor BorderLight = SKColor.Parse("#C6C6C6");

    public static readonly SKColor PieceFillA = SKColor.Parse("#EDF5FF");
    public static readonly SKColor PieceFillB = SKColor.Parse("#D0E2FF");
    public static readonly SKColor PieceStroke = SKColor.Parse("#0F62FE");

    public static readonly SKColor TrimFill = SKColor.Parse("#E0E0E0");
    public static readonly SKColor TrimStroke = SKColor.Parse("#393939");

    public static readonly SKColor KerfFill = SKColor.Parse("#161616");
    public static readonly SKColor OverhangFill = SKColor.Parse("#DA1E28");

    public static readonly SKColor RemnantFill = SKColor.Parse("#DEFBE6");
    public static readonly SKColor RemnantStroke = SKColor.Parse("#198038");

    public static readonly SKColor ScrapFill = SKColor.Parse("#FFF1F1");
    public static readonly SKColor ScrapStroke = SKColor.Parse("#A2191F");

    public static readonly SKColor InterruptedBg = SKColor.Parse("#FFF1F1");
    public static readonly SKColor InterruptedBorder = SKColor.Parse("#A2191F");
    public static readonly SKColor InterruptedText = SKColor.Parse("#750E13");

    public static readonly SKColor SucceededBadgeBg = SKColor.Parse("#DEFBE6");
    public static readonly SKColor SucceededBadgeBorder = SKColor.Parse("#198038");
    public static readonly SKColor SucceededBadgeText = SKColor.Parse("#0E6027");

    public static float GetBodyTop(bool isInterrupted)
    {
        return Margin + HeaderHeight + (isInterrupted ? InterruptedBannerHeight + 6f : 0f) + 6f;
    }

    public static float GetUsableBodyHeight(bool isInterrupted)
    {
        return BodyBottom - GetBodyTop(isInterrupted);
    }
}
