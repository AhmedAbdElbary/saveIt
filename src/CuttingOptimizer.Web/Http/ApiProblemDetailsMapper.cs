using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>Maps boundary outcomes, HTTP status errors, and exceptions to redacted RFC 9457 Problem Details.</summary>
public static class ApiProblemDetailsMapper
{
    private const string InternalErrorCode = "internal_error";
    private const string MethodNotAllowedErrorCode = "method_not_allowed";
    private const string UnsupportedMediaTypeErrorCode = "unsupported_media_type";
    private const string RouteNotFoundErrorCode = "not_found";

    public static ApiProblemDetails Create(
        int status, string errorCode, string title, string detail,
        IReadOnlyList<ApiFieldError>? errors = null, string? instance = null, string? traceId = null)
    {
        return JobResponseMapper.CreateProblem(status, errorCode, title, detail, errors, instance, traceId);
    }

    public static ApiProblemDetails WithRequestContext(ApiProblemDetails problem, HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(context);
        return problem with
        {
            Instance = problem.Instance ?? context.Request.Path.Value,
            TraceId = problem.TraceId ?? ResolveTraceId(context)
        };
    }

    public static ApiProblemDetails CreatePayloadTooLarge(string? instance = null, string? traceId = null)
    {
        return Create(StatusCodes.Status413PayloadTooLarge, ApiContractConstants.ErrorCodes.PayloadTooLarge,
            "Payload too large", $"Request body exceeds the {ApiContractConstants.MaxRequestBodyBytes}-byte (1 MiB) limit.",
            instance: instance, traceId: traceId);
    }

    public static ApiProblemDetails CreatePersistenceUnavailable(string? instance = null, string? traceId = null)
    {
        return Create(StatusCodes.Status503ServiceUnavailable, ApiContractConstants.ErrorCodes.PersistenceUnavailable,
            "Persistence unavailable", "Durable persistence is currently unavailable. Please retry later.",
            instance: instance, traceId: traceId);
    }

    public static ApiProblemDetails FromStatusCode(int statusCode, string? instance = null, string? traceId = null)
    {
        return statusCode switch
        {
            StatusCodes.Status400BadRequest => Create(statusCode, ApiContractConstants.ErrorCodes.InvalidJson,
                "Bad request", "The request could not be processed.", instance: instance, traceId: traceId),
            StatusCodes.Status404NotFound => Create(statusCode, RouteNotFoundErrorCode,
                "Not found", "The requested API resource was not found.", instance: instance, traceId: traceId),
            StatusCodes.Status405MethodNotAllowed => Create(statusCode, MethodNotAllowedErrorCode,
                "Method not allowed", "The HTTP method is not supported for this resource.", instance: instance, traceId: traceId),
            StatusCodes.Status413PayloadTooLarge => CreatePayloadTooLarge(instance, traceId),
            StatusCodes.Status415UnsupportedMediaType => Create(statusCode, UnsupportedMediaTypeErrorCode,
                "Unsupported media type", "Content-Type must be application/json.", instance: instance, traceId: traceId),
            StatusCodes.Status503ServiceUnavailable => CreatePersistenceUnavailable(instance, traceId),
            _ => Create(statusCode >= 400 ? statusCode : StatusCodes.Status500InternalServerError, InternalErrorCode,
                "Request failed", "An unexpected error occurred while processing the request.", instance: instance, traceId: traceId)
        };
    }

    public static ApiProblemDetails FromException(Exception exception, string? instance = null, string? traceId = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is BadHttpRequestException badRequest)
        {
            if (badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge) { return CreatePayloadTooLarge(instance, traceId); }
            if (badRequest.StatusCode == StatusCodes.Status415UnsupportedMediaType) { return FromStatusCode(StatusCodes.Status415UnsupportedMediaType, instance, traceId); }
            return Create(StatusCodes.Status400BadRequest, ApiContractConstants.ErrorCodes.InvalidJson,
                "Invalid request", "The HTTP request body could not be read as valid JSON.", instance: instance, traceId: traceId);
        }

        if (IsPersistenceUnavailable(exception)) { return CreatePersistenceUnavailable(instance, traceId); }

        // Never expose exception messages, stack traces, SQL, or paths in API responses.
        return Create(StatusCodes.Status500InternalServerError, InternalErrorCode,
            "Internal server error", "An unexpected error occurred while processing the request.", instance: instance, traceId: traceId);
    }

    public static IResult ToHttpResult(ApiProblemDetails problem, HttpContext? httpContext = null)
    {
        var enriched = httpContext is null ? problem : WithRequestContext(problem, httpContext);
        return Results.Json(enriched, ApiJsonSerialization.StrictOptions, contentType: "application/problem+json", statusCode: enriched.Status);
    }

    public static async Task WriteProblemAsync(HttpContext context, ApiProblemDetails problem)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(problem);
        var enriched = WithRequestContext(problem, context);
        context.Response.Headers.ContentLength = null;
        context.Response.StatusCode = enriched.Status;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(enriched, ApiJsonSerialization.StrictOptions, "application/problem+json", context.RequestAborted);
    }

    private static bool IsPersistenceUnavailable(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is PersistenceUnavailableException or DbException or SocketException or TimeoutException) { return true; }
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions) { pending.Push(inner); }
            }
            else if (current.InnerException is not null) { pending.Push(current.InnerException); }
        }

        return false;
    }

    private static string ResolveTraceId(HttpContext context)
    {
        return Activity.Current?.Id ?? context.TraceIdentifier;
    }
}
