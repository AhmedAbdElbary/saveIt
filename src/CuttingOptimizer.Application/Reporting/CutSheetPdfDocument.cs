namespace CuttingOptimizer.Application.Reporting;

/// <summary>Immutable rendered PDF cut sheet with content metadata and a safe suggested file name.</summary>
public sealed class CutSheetPdfDocument
{
    /// <summary>Standard MIME content type for PDF responses.</summary>
    public const string PdfContentType = "application/pdf";

    private readonly byte[] _content;

    /// <summary>Creates a validated PDF document wrapper.</summary>
    public CutSheetPdfDocument(byte[] content, string suggestedFileName, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0)
        {
            throw new ArgumentException("Rendered PDF content must not be empty.", nameof(content));
        }

        if (string.IsNullOrWhiteSpace(suggestedFileName))
        {
            throw new ArgumentException("Suggested file name must not be null or whitespace.", nameof(suggestedFileName));
        }

        if (pageCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageCount), "Rendered PDF page count must be positive.");
        }

        _content = (byte[])content.Clone();
        SuggestedFileName = suggestedFileName;
        PageCount = pageCount;
    }

    /// <summary>Read-only view of the rendered PDF bytes.</summary>
    public ReadOnlyMemory<byte> Content
    {
        get
        {
            return _content;
        }
    }

    /// <summary>MIME type (<c>application/pdf</c>).</summary>
    public string ContentType
    {
        get
        {
            return PdfContentType;
        }
    }

    /// <summary>Safe download file name derived from the logical job identifier.</summary>
    public string SuggestedFileName { get; }

    /// <summary>Total number of rendered pages.</summary>
    public int PageCount { get; }

    /// <summary>Returns an isolated copy of the rendered PDF bytes.</summary>
    public byte[] ToArray()
    {
        return (byte[])_content.Clone();
    }

    /// <summary>Builds a deterministic, header-safe PDF file name for the specified job ID.</summary>
    public static string BuildSuggestedFileName(Guid jobId)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("Job identifier must not be empty.", nameof(jobId));
        }

        return $"cut-sheet-{jobId:D}.pdf";
    }
}
