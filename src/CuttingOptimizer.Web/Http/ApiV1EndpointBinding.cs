using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>HTTP request binding helpers for /api/v1 endpoints sharing size-cap, JSON, and Problem Details rules.</summary>
public sealed class ApiV1EndpointBinding
{
    private readonly ApiBoundaryValidation _validation;

    public ApiV1EndpointBinding(ApiBoundaryValidation validation)
    {
        _validation = validation ?? throw new ArgumentNullException(nameof(validation));
    }

    public Task<BoundaryValidationResult<byte[]>> ReadJsonBodyAsync(HttpContext context, CancellationToken cancellationToken = default)
    {
        return ApiV1JsonBodyReader.ReadJsonBodyAsync(context, cancellationToken);
    }

    public async Task<BoundaryValidationResult<T>> BindStrictJsonAsync<T>(HttpContext context, CancellationToken cancellationToken = default) where T : class
    {
        var bodyResult = await ReadJsonBodyAsync(context, cancellationToken);
        if (!bodyResult.IsSuccess) { return new(null, bodyResult.Error); }
        var parsed = _validation.ValidateStrictJson<T>(bodyResult.Value!);
        return parsed.IsSuccess ? parsed : new(null, ApiProblemDetailsMapper.WithRequestContext(parsed.Error!, context));
    }

    public async Task<JobSubmissionMappingResult> BindJobSubmissionAsync(
        HttpContext context, Guid jobId, DateTime submittedAtUtc, CancellationToken cancellationToken = default)
    {
        var bodyResult = await ReadJsonBodyAsync(context, cancellationToken);
        if (!bodyResult.IsSuccess) { return new(null, null, bodyResult.Error); }

        var hasHeader = context.Request.Headers.TryGetValue(ApiContractConstants.IdempotencyKeyHeaderName, out var values);
        if (hasHeader && values.Count > 1)
        {
            const string message = "Only a single Idempotency-Key header value is permitted.";
            var duplicateHeaderError = ApiProblemDetailsMapper.Create(
                StatusCodes.Status400BadRequest,
                ApiContractConstants.ErrorCodes.InvalidIdempotencyKey,
                "Invalid Idempotency-Key",
                message,
                [new ApiFieldError(ApiContractConstants.IdempotencyKeyHeaderName, ApiContractConstants.FieldErrorCodes.InvalidFormat, message)]);
            return new(null, null, ApiProblemDetailsMapper.WithRequestContext(duplicateHeaderError, context));
        }

        var idempotencyKey = hasHeader ? values[0] : null;
        var mapped = _validation.ValidateJobSubmission(bodyResult.Value!, idempotencyKey, jobId, submittedAtUtc);
        return mapped.IsSuccess ? mapped : new(null, null, ApiProblemDetailsMapper.WithRequestContext(mapped.Error!, context));
    }
}
