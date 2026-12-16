using System.Text.Json.Serialization;

namespace CuttingOptimizer.Shared.Contracts.V1;

/// <summary>Structured field-level validation error reported in <see cref="ApiProblemDetails.Errors"/>.</summary>
public sealed record ApiFieldError(
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

/// <summary>RFC 9457 Problem Details envelope with stable machine codes and field errors.</summary>
public sealed record ApiProblemDetails(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("status")] int Status,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("instance")] string? Instance,
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("errorCode")] string ErrorCode,
    [property: JsonPropertyName("errors")] IReadOnlyList<ApiFieldError> Errors,
    [property: JsonPropertyName("traceId")] string? TraceId = null);
