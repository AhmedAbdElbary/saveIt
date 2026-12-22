namespace CuttingOptimizer.Application.Reporting;

/// <summary>Thrown when cut-sheet PDF rendering fails due to native assets, fonts, glyphs, or PDF output errors.</summary>
public sealed class CutSheetRenderingException : Exception
{
    /// <summary>Creates a rendering exception with an actionable error message.</summary>
    public CutSheetRenderingException(string message)
        : base(message)
    {
    }

    /// <summary>Creates a rendering exception with an actionable error message and root cause.</summary>
    public CutSheetRenderingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
