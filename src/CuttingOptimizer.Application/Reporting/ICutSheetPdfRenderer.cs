namespace CuttingOptimizer.Application.Reporting;

/// <summary>Port for rendering a committed cutting-plan snapshot into a vector PDF cut sheet.</summary>
public interface ICutSheetPdfRenderer
{
    /// <summary>
    /// Renders the supplied immutable cut-sheet report snapshot to a PDF document without rerunning optimization.
    /// </summary>
    /// <param name="report">Validated report snapshot derived from a committed job result.</param>
    /// <param name="cancellationToken">Cooperative cancellation token checked between pages and bars.</param>
    /// <returns>The rendered PDF document bytes, content type, safe suggested file name, and page count.</returns>
    CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default);
}
