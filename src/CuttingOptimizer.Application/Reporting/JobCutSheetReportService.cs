using CuttingOptimizer.Application.Jobs;

namespace CuttingOptimizer.Application.Reporting;

/// <summary>Distinguishes missing, non-terminal, terminal-without-plan, and renderable committed cut-sheet states.</summary>
public enum JobCutSheetReportAvailability
{
    Available,
    NotTerminal,
    TerminalWithoutPlan,
    NotFound
}

/// <summary>Result of loading and projecting a committed job result snapshot into a cut-sheet report model.</summary>
public sealed class JobCutSheetReportModelOutcome
{
    public JobCutSheetReportModelOutcome(
        JobCutSheetReportAvailability availability,
        JobStatus? currentStatus,
        CutSheetReportModel? report)
    {
        if (!Enum.IsDefined(availability))
        {
            throw new ArgumentOutOfRangeException(nameof(availability), availability, "Unsupported cut-sheet report availability.");
        }

        if (availability == JobCutSheetReportAvailability.Available && report is null)
        {
            throw new ArgumentNullException(nameof(report), "Available report outcome requires a projected report model.");
        }

        if (availability != JobCutSheetReportAvailability.Available && report is not null)
        {
            throw new ArgumentException("Non-available report outcome must not carry a report model.", nameof(report));
        }

        Availability = availability;
        CurrentStatus = currentStatus;
        Report = report;
    }

    public JobCutSheetReportAvailability Availability { get; }

    public JobStatus? CurrentStatus { get; }

    public CutSheetReportModel? Report { get; }
}

/// <summary>Result of generating a saved-result cut-sheet PDF without invoking any optimizer.</summary>
public sealed class JobCutSheetReportOutcome
{
    public JobCutSheetReportOutcome(
        JobCutSheetReportAvailability availability,
        JobStatus? currentStatus,
        CutSheetPdfDocument? document)
    {
        if (!Enum.IsDefined(availability))
        {
            throw new ArgumentOutOfRangeException(nameof(availability), availability, "Unsupported cut-sheet report availability.");
        }

        if (availability == JobCutSheetReportAvailability.Available && document is null)
        {
            throw new ArgumentNullException(nameof(document), "Available report outcome requires a rendered PDF document.");
        }

        if (availability != JobCutSheetReportAvailability.Available && document is not null)
        {
            throw new ArgumentException("Non-available report outcome must not carry a rendered PDF document.", nameof(document));
        }

        Availability = availability;
        CurrentStatus = currentStatus;
        Document = document;
    }

    public JobCutSheetReportAvailability Availability { get; }

    public JobStatus? CurrentStatus { get; }

    public CutSheetPdfDocument? Document { get; }
}

/// <summary>
/// Narrow reporting use case that loads committed historical results via <see cref="IJobQueryPort"/>,
/// projects <see cref="CutSheetReportModel"/>, and renders via <see cref="ICutSheetPdfRenderer"/> without rerunning optimization.
/// </summary>
public sealed class JobCutSheetReportService
{
    private readonly IJobQueryPort _queryPort;
    private readonly ICutSheetPdfRenderer _pdfRenderer;

    public JobCutSheetReportService(IJobQueryPort queryPort, ICutSheetPdfRenderer pdfRenderer)
    {
        _queryPort = queryPort ?? throw new ArgumentNullException(nameof(queryPort));
        _pdfRenderer = pdfRenderer ?? throw new ArgumentNullException(nameof(pdfRenderer));
    }

    /// <summary>Loads the committed snapshot, projects the report model, and renders the PDF document.</summary>
    public async Task<JobCutSheetReportOutcome> GenerateAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        var loaded = await LoadReportAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (loaded.Availability != JobCutSheetReportAvailability.Available)
        {
            return new JobCutSheetReportOutcome(loaded.Availability, loaded.CurrentStatus, null);
        }

        var document = RenderReport(loaded.Report!, cancellationToken);
        return new JobCutSheetReportOutcome(JobCutSheetReportAvailability.Available, loaded.CurrentStatus, document);
    }

    /// <summary>Loads and validates the committed historical result snapshot without consuming a rendering slot.</summary>
    public async Task<JobCutSheetReportModelOutcome> LoadReportAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("Job identifier must not be empty.", nameof(jobId));
        }

        var readOutcome = await _queryPort.GetCommittedResultAsync(jobId, cancellationToken).ConfigureAwait(false);
        switch (readOutcome.Availability)
        {
            case CommittedJobResultAvailability.NotFound:
                return new JobCutSheetReportModelOutcome(JobCutSheetReportAvailability.NotFound, null, null);
            case CommittedJobResultAvailability.NotTerminal:
                return new JobCutSheetReportModelOutcome(JobCutSheetReportAvailability.NotTerminal, readOutcome.CurrentStatus, null);
            case CommittedJobResultAvailability.TerminalWithoutPlan:
                return new JobCutSheetReportModelOutcome(JobCutSheetReportAvailability.TerminalWithoutPlan, readOutcome.CurrentStatus, null);
            case CommittedJobResultAvailability.Available:
                CutSheetReportModel model;
                try
                {
                    model = CutSheetReportModel.FromCommittedResult(readOutcome.Result!);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
                {
                    throw new CutSheetRenderingException(
                        $"Committed result snapshot for job '{jobId:D}' could not be projected for PDF rendering.",
                        ex);
                }

                return new JobCutSheetReportModelOutcome(JobCutSheetReportAvailability.Available, readOutcome.CurrentStatus, model);
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(readOutcome),
                    readOutcome.Availability,
                    "Unsupported committed result availability.");
        }
    }

    /// <summary>Renders an already-projected immutable cut-sheet snapshot to a PDF document.</summary>
    public CutSheetPdfDocument RenderReport(
        CutSheetReportModel report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        return _pdfRenderer.Render(report, cancellationToken);
    }
}
