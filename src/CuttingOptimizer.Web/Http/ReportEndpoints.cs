using System.Diagnostics;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Infrastructure.Reporting;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CuttingOptimizer.Web.Http;

/// <summary>DI registration and HTTP endpoint mapping for saved-result cut-sheet PDF downloads.</summary>
public static class ReportEndpoints
{
    private static readonly byte[] PdfHeaderSignature = "%PDF-"u8.ToArray();

    public static IServiceCollection AddCutSheetReporting(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddReportRenderingOptions();
        services.TryAddSingleton<ICutSheetPdfRenderer, SkiaCutSheetPdfRenderer>();
        services.TryAddSingleton<CutSheetRenderGate>();
        services.TryAddScoped<JobCutSheetReportService>(static provider =>
        {
            var queryPort = provider.GetRequiredService<IJobQueryPort>();
            var pdfRenderer = provider.GetRequiredService<ICutSheetPdfRenderer>();
            return new JobCutSheetReportService(queryPort, pdfRenderer);
        });
        return services;
    }

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapApiV1Group().MapGroup("/jobs");
        group.MapGet("/{id}/report.pdf", HandleGetJobReportPdfAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleGetJobReportPdfAsync(
        HttpContext context,
        string id,
        ApiBoundaryValidation boundaryValidation,
        CutSheetRenderGate renderGate)
    {
        if (!boundaryValidation.TryParseJobId(id, out var jobId, out var idError))
        {
            return ApiProblemDetailsMapper.ToHttpResult(idError!, context);
        }

        var queryPort = context.RequestServices.GetService<IJobQueryPort>();
        if (queryPort is null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(ApiProblemDetailsMapper.CreatePersistenceUnavailable(), context);
        }

        var reportService = context.RequestServices.GetRequiredService<JobCutSheetReportService>();
        JobCutSheetReportModelOutcome loaded;
        try
        {
            loaded = await reportService.LoadReportAsync(jobId, context.RequestAborted);
        }
        catch (CutSheetRenderingException ex)
        {
            LogReportErrorSafely(context, ex, jobId, "Snapshot projection failed for cut-sheet PDF.");
            return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderingFailed(), context);
        }

        switch (loaded.Availability)
        {
            case JobCutSheetReportAvailability.NotFound:
                return ApiProblemDetailsMapper.ToHttpResult(
                    ApiProblemDetailsMapper.Create(
                        StatusCodes.Status404NotFound,
                        ApiContractConstants.ErrorCodes.JobNotFound,
                        "Job not found",
                        "The requested job does not exist."),
                    context);
            case JobCutSheetReportAvailability.NotTerminal:
                return ApiProblemDetailsMapper.ToHttpResult(
                    ApiProblemDetailsMapper.Create(
                        StatusCodes.Status409Conflict,
                        ApiContractConstants.ErrorCodes.JobNotTerminal,
                        "Job not terminal",
                        "Result is unavailable until the job reaches a terminal state."),
                    context);
            case JobCutSheetReportAvailability.TerminalWithoutPlan:
                return ApiProblemDetailsMapper.ToHttpResult(
                    ApiProblemDetailsMapper.Create(
                        StatusCodes.Status404NotFound,
                        ApiContractConstants.ErrorCodes.ResultNotAvailable,
                        "Result not available",
                        $"Terminal job ({loaded.CurrentStatus}) completed without a retained feasible plan."),
                    context);
            case JobCutSheetReportAvailability.Available:
                break;
            default:
                LogReportErrorSafely(context, null, jobId, $"Unexpected report availability '{loaded.Availability}'.");
                return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderingFailed(), context);
        }

        var acquired = await renderGate.TryAcquireAsync(context.RequestAborted);
        if (!acquired)
        {
            return ApiProblemDetailsMapper.ToHttpResult(CreateReportRendererBusy(), context);
        }

        try
        {
            using var renderCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            renderCts.CancelAfter(renderGate.Settings.RenderTimeout);

            CutSheetPdfDocument document;
            try
            {
                document = reportService.RenderReport(loaded.Report!, renderCts.Token);
                renderCts.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                LogReportErrorSafely(context, ex, jobId, "Cut-sheet PDF rendering timed out.");
                return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderTimeout(), context);
            }
            catch (TimeoutException ex)
            {
                LogReportErrorSafely(context, ex, jobId, "Cut-sheet PDF rendering timed out.");
                return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderTimeout(), context);
            }
            catch (CutSheetRenderingException ex)
            {
                LogReportErrorSafely(context, ex, jobId, "Cut-sheet PDF rendering failed.");
                return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderingFailed(), context);
            }
            catch (Exception ex)
            {
                LogReportErrorSafely(context, ex, jobId, "Unexpected failure while rendering cut-sheet PDF.");
                return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderingFailed(), context);
            }

            if (document is null || !HasValidPdfOutput(document, renderGate.Settings.MaxPdfBytes))
            {
                LogReportErrorSafely(context, null, jobId, "Rendered cut-sheet PDF failed output integrity checks.");
                return ApiProblemDetailsMapper.ToHttpResult(CreateReportRenderingFailed(), context);
            }

            var suggestedFileName = CutSheetPdfDocument.BuildSuggestedFileName(jobId);
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.ContentDisposition = $"attachment; filename=\"{suggestedFileName}\"";
            return Results.File(document.ToArray(), CutSheetPdfDocument.PdfContentType);
        }
        finally
        {
            renderGate.Release();
        }
    }

    private static bool HasValidPdfOutput(CutSheetPdfDocument document, int maxPdfBytes)
    {
        var span = document.Content.Span;
        if (span.Length == 0 || span.Length > maxPdfBytes)
        {
            return false;
        }

        if (span.Length < PdfHeaderSignature.Length)
        {
            return false;
        }

        return span[..PdfHeaderSignature.Length].SequenceEqual(PdfHeaderSignature);
    }

    private static ApiProblemDetails CreateReportRenderingFailed()
    {
        return ApiProblemDetailsMapper.Create(
            StatusCodes.Status500InternalServerError,
            ApiContractConstants.ErrorCodes.ReportRenderingFailed,
            "Report rendering failed",
            "The PDF cut sheet could not be rendered from the committed job result.");
    }

    private static ApiProblemDetails CreateReportRenderTimeout()
    {
        return ApiProblemDetailsMapper.Create(
            StatusCodes.Status504GatewayTimeout,
            ApiContractConstants.ErrorCodes.ReportRenderTimeout,
            "Report render timeout",
            "PDF cut sheet rendering exceeded the configured time budget.");
    }

    private static ApiProblemDetails CreateReportRendererBusy()
    {
        return ApiProblemDetailsMapper.Create(
            StatusCodes.Status503ServiceUnavailable,
            ApiContractConstants.ErrorCodes.ReportRendererBusy,
            "Report renderer busy",
            "The PDF renderer is temporarily at capacity. Please retry later.");
    }

    private static void LogReportErrorSafely(
        HttpContext context,
        Exception? exception,
        Guid jobId,
        string message)
    {
        try
        {
            var logger = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("CuttingOptimizer.Web.Http.ReportEndpoints");
            var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
            if (exception is not null)
            {
                logger?.LogError(exception, "{Message} JobId={JobId} TraceId={TraceId}", message, jobId, traceId);
            }
            else
            {
                logger?.LogError("{Message} JobId={JobId} TraceId={TraceId}", message, jobId, traceId);
            }
        }
        catch
        {
            // Diagnostic logging failures must never mask the redacted API error response.
        }
    }

    private sealed class CutSheetRenderGate : IDisposable
    {
        private readonly SemaphoreSlim _semaphore;

        public CutSheetRenderGate(ReportRenderingSettings settings)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _semaphore = new SemaphoreSlim(settings.MaxConcurrentRenders, settings.MaxConcurrentRenders);
        }

        public ReportRenderingSettings Settings { get; }

        public Task<bool> TryAcquireAsync(CancellationToken cancellationToken)
        {
            return _semaphore.WaitAsync(Settings.AcquireWaitTimeout, cancellationToken);
        }

        public void Release()
        {
            _semaphore.Release();
        }

        public void Dispose()
        {
            _semaphore.Dispose();
        }
    }
}
