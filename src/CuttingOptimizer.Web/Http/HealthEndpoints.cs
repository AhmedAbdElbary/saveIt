using System.Text.Json;
using Npgsql;

namespace CuttingOptimizer.Web.Http;

/// <summary>Operational liveness and readiness endpoints mapped outside /api/v1.</summary>
public static class HealthEndpoints
{
    private const string HealthyStatus = "Healthy";
    private const string UnhealthyStatus = "Unhealthy";
    private const int ReadinessCommandTimeoutSeconds = 2;
    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromSeconds(ReadinessCommandTimeoutSeconds);

    private static readonly JsonSerializerOptions HealthJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/health/live", HandleLiveness);
        endpoints.MapGet("/health/ready", (Delegate)HandleReadinessAsync);
        return endpoints;
    }

    private static IResult HandleLiveness()
    {
        return CreateStatusResult(HealthyStatus, StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleReadinessAsync(HttpContext context)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeoutCts.CancelAfter(ReadinessTimeout);

        try
        {
            var dataSource = context.RequestServices.GetService<NpgsqlDataSource>();
            if (dataSource is null)
            {
                return CreateStatusResult(UnhealthyStatus, StatusCodes.Status503ServiceUnavailable);
            }

            await using var connection = await dataSource.OpenConnectionAsync(timeoutCts.Token).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            command.CommandTimeout = ReadinessCommandTimeoutSeconds;
            _ = await command.ExecuteScalarAsync(timeoutCts.Token).ConfigureAwait(false);
            return CreateStatusResult(HealthyStatus, StatusCodes.Status200OK);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return CreateStatusResult(UnhealthyStatus, StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception ex)
        {
            LogReadinessFailureSafely(context, ex);
            return CreateStatusResult(UnhealthyStatus, StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult CreateStatusResult(string status, int statusCode)
    {
        return Results.Json(
            new HealthStatusResponse(status),
            HealthJsonOptions,
            contentType: "application/json",
            statusCode: statusCode);
    }

    private static void LogReadinessFailureSafely(HttpContext context, Exception exception)
    {
        try
        {
            var logger = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("CuttingOptimizer.Web.Http.HealthEndpoints");
            logger?.LogWarning("Readiness check failed ({ExceptionType}).", exception.GetType().Name);
        }
        catch
        {
            // Diagnostic logging failures must never mask the redacted readiness response.
        }
    }

    private sealed record HealthStatusResponse(string Status);
}
