using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>HTTP endpoint mapping for idempotent durable job cancellation under /api/v1/jobs.</summary>
public static class JobCancellationEndpoints
{
    public static IEndpointRouteBuilder MapJobCancellationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapApiV1Group().MapGroup("/jobs");
        group.MapPost("/{id}/cancel", (Delegate)HandleCancelJobAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleCancelJobAsync(
        HttpContext context,
        string id,
        ApiBoundaryValidation boundaryValidation)
    {
        if (!boundaryValidation.TryParseJobId(id, out var jobId, out var idError))
        {
            return ApiProblemDetailsMapper.ToHttpResult(idError!, context);
        }

        var cancellationPort = context.RequestServices.GetService<IJobCancellationPort>();
        if (cancellationPort is null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(ApiProblemDetailsMapper.CreatePersistenceUnavailable(), context);
        }

        var timeProvider = context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        var result = await cancellationPort.RequestCancellationAsync(
            jobId,
            timeProvider.GetUtcNow().UtcDateTime,
            context.RequestAborted);

        var (statusCode, body, error) = JobResponseMapper.MapCancellation(result);
        if (error is not null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(error, context);
        }

        return Results.Json(
            body!,
            ApiJsonSerialization.StrictOptions,
            contentType: "application/json",
            statusCode: statusCode);
    }
}
