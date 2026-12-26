using System.Globalization;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Validation;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>HTTP endpoint mapping for the frozen non-cancellation, non-PDF /api/v1/jobs API.</summary>
public static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapApiV1Group().MapGroup("/jobs");
        group.MapPost(string.Empty, HandleSubmitJobAsync);
        group.MapGet(string.Empty, (Delegate)HandleListJobsAsync);
        group.MapGet("/{id}", HandleGetJobStatusAsync);
        group.MapGet("/{id}/result", HandleGetJobResultAsync);
        group.MapGet("/{id}/usage", HandleGetJobUsageAsync);
        return endpoints;
    }

    private static async Task<IResult> HandleSubmitJobAsync(
        HttpContext context,
        ApiV1EndpointBinding endpointBinding,
        ApiBoundaryValidation boundaryValidation)
    {
        var bodyResult = await endpointBinding.ReadJsonBodyAsync(context, context.RequestAborted);
        if (!bodyResult.IsSuccess)
        {
            return ApiProblemDetailsMapper.ToHttpResult(bodyResult.Error!, context);
        }

        if (!TryReadSingleIdempotencyKey(context, out var idempotencyKey, out var headerError))
        {
            return ApiProblemDetailsMapper.ToHttpResult(headerError!, context);
        }

        // D1 Option B: extract ceiling-independent replay identity before checking current ServerLimits
        // so identical replays and 409 conflicts work accurately even after ceilings are tightened.
        var identity = JobRequestMapper.TryExtractSubmissionIdentityJson(bodyResult.Value!, idempotencyKey);
        if (!identity.IsSuccess)
        {
            return ApiProblemDetailsMapper.ToHttpResult(identity.Error!, context);
        }

        var queryPort = context.RequestServices.GetService<IJobQueryPort>();
        var submissionPort = context.RequestServices.GetService<IJobSubmissionPort>();
        if (queryPort is not null && submissionPort is not null)
        {
            var existing = await queryPort.GetByIdempotencyKeyAsync(identity.IdempotencyKey!, context.RequestAborted);
            if (existing is not null)
            {
                var isMatch = string.Equals(existing.RequestFingerprint, identity.Fingerprint!.Value, StringComparison.Ordinal)
                    && string.Equals(existing.Snapshot.TrustedOwner, boundaryValidation.TrustedOwner.OwnerId, StringComparison.Ordinal);

                var replayResult = isMatch
                    ? new JobAcceptanceResult(JobAcceptanceOutcome.IdempotentReplay, existing.Snapshot)
                    : new JobAcceptanceResult(JobAcceptanceOutcome.IdempotencyConflict, null);

                return ToSubmissionHttpResult(JobResponseMapper.MapSubmission(replayResult), context);
            }
        }

        var timeProvider = context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        var mapped = boundaryValidation.ValidateJobSubmission(
            bodyResult.Value!,
            identity.IdempotencyKey,
            Guid.NewGuid(),
            timeProvider.GetUtcNow().UtcDateTime);

        if (!mapped.IsSuccess)
        {
            return ApiProblemDetailsMapper.ToHttpResult(mapped.Error!, context);
        }

        // D2: enforce TA-015 fresh-bar feasibility before invoking IJobSubmissionPort.AcceptAsync
        // and before returning 503 for unconfigured persistence so invalid requests always yield 400.
        var feasibility = JobSubmissionPreflightValidator.ValidateFreshBarFeasibility(mapped.Command!.Problem);
        if (!feasibility.IsSuccess)
        {
            var fieldErrors = MapFreshBarErrors(feasibility.Errors);
            var problem = ApiProblemDetailsMapper.Create(
                StatusCodes.Status400BadRequest,
                ApiContractConstants.ErrorCodes.ValidationFailed,
                "Validation failed",
                "One or more request fields are invalid.",
                fieldErrors);

            return ApiProblemDetailsMapper.ToHttpResult(problem, context);
        }

        if (queryPort is null || submissionPort is null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(ApiProblemDetailsMapper.CreatePersistenceUnavailable(), context);
        }

        var acceptance = await submissionPort.AcceptAsync(mapped.Command!, context.RequestAborted);
        return ToSubmissionHttpResult(JobResponseMapper.MapSubmission(acceptance), context);
    }

    private static async Task<IResult> HandleListJobsAsync(HttpContext context)
    {
        if (!TryParsePageSizeQuery(context.Request.Query, out var effectivePageSize, out var pageSizeError))
        {
            return ApiProblemDetailsMapper.ToHttpResult(pageSizeError!, context);
        }

        if (!TryParseCursorQuery(context.Request.Query, out var cursor, out var cursorError))
        {
            return ApiProblemDetailsMapper.ToHttpResult(cursorError!, context);
        }

        var queryPort = context.RequestServices.GetService<IJobQueryPort>();
        if (queryPort is null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(ApiProblemDetailsMapper.CreatePersistenceUnavailable(), context);
        }

        var page = await queryPort.ListJobsAsync(new JobListQuery(effectivePageSize, cursor), context.RequestAborted);
        var response = JobResponseMapper.MapList(page, effectivePageSize);
        return Results.Json(
            response,
            ApiJsonSerialization.StrictOptions,
            contentType: "application/json",
            statusCode: StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleGetJobStatusAsync(
        HttpContext context,
        string id,
        ApiBoundaryValidation boundaryValidation)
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

        var snapshot = await queryPort.GetStatusAsync(jobId, context.RequestAborted);
        if (snapshot is null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(
                ApiProblemDetailsMapper.Create(
                    StatusCodes.Status404NotFound,
                    ApiContractConstants.ErrorCodes.JobNotFound,
                    "Job not found",
                    "The requested job does not exist."),
                context);
        }

        var response = JobResponseMapper.MapStatus(snapshot);
        return Results.Json(
            response,
            ApiJsonSerialization.StrictOptions,
            contentType: "application/json",
            statusCode: StatusCodes.Status200OK);
    }

    private static async Task<IResult> HandleGetJobResultAsync(
        HttpContext context,
        string id,
        ApiBoundaryValidation boundaryValidation)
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

        var outcome = await queryPort.GetCommittedResultAsync(jobId, context.RequestAborted);
        var (statusCode, body, error) = JobResponseMapper.MapResult(outcome);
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

    private static async Task<IResult> HandleGetJobUsageAsync(
        HttpContext context,
        string id,
        ApiBoundaryValidation boundaryValidation)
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

        var audit = await queryPort.GetUsageAuditAsync(jobId, context.RequestAborted);
        if (audit is null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(
                ApiProblemDetailsMapper.Create(
                    StatusCodes.Status404NotFound,
                    ApiContractConstants.ErrorCodes.JobNotFound,
                    "Job not found",
                    "The requested job does not exist."),
                context);
        }

        var response = JobResponseMapper.MapUsageAudit(audit);
        return Results.Json(
            response,
            ApiJsonSerialization.StrictOptions,
            contentType: "application/json",
            statusCode: StatusCodes.Status200OK);
    }

    private static bool TryReadSingleIdempotencyKey(
        HttpContext context,
        out string? idempotencyKey,
        out ApiProblemDetails? error)
    {
        var hasHeader = context.Request.Headers.TryGetValue(ApiContractConstants.IdempotencyKeyHeaderName, out var values);
        if (hasHeader && values.Count > 1)
        {
            const string message = "Only a single Idempotency-Key header value is permitted.";
            idempotencyKey = null;
            error = ApiProblemDetailsMapper.Create(
                StatusCodes.Status400BadRequest,
                ApiContractConstants.ErrorCodes.InvalidIdempotencyKey,
                "Invalid Idempotency-Key",
                message,
                [new ApiFieldError(ApiContractConstants.IdempotencyKeyHeaderName, ApiContractConstants.FieldErrorCodes.InvalidFormat, message)]);
            return false;
        }

        idempotencyKey = hasHeader ? values[0] : null;
        error = null;
        return true;
    }

    private static IResult ToSubmissionHttpResult(
        (int StatusCode, JobSubmissionResponse? Body, ApiProblemDetails? Error) mapped,
        HttpContext context)
    {
        if (mapped.Error is not null)
        {
            return ApiProblemDetailsMapper.ToHttpResult(mapped.Error, context);
        }

        var body = mapped.Body!;
        context.Response.Headers.Location = $"{ApiContractConstants.ApiBasePath}/jobs/{body.JobId:D}";
        return Results.Json(
            body,
            ApiJsonSerialization.StrictOptions,
            contentType: "application/json",
            statusCode: mapped.StatusCode);
    }

    private static List<ApiFieldError> MapFreshBarErrors(IReadOnlyList<ValidationError> errors)
    {
        var mapped = new List<ApiFieldError>(errors.Count);
        for (var i = 0; i < errors.Count; i++)
        {
            var err = errors[i];
            if (err.Field.StartsWith("demand[", StringComparison.Ordinal))
            {
                mapped.Add(new ApiFieldError(err.Field, ApiContractConstants.FieldErrorCodes.InfeasibleFreshBar, err.Reason));
            }
            else
            {
                mapped.Add(JobRequestMapper.NormalizeDomainError(err));
            }
        }

        return mapped;
    }

    private static bool TryParsePageSizeQuery(
        IQueryCollection query,
        out int effectivePageSize,
        out ApiProblemDetails? error)
    {
        if (!query.TryGetValue("pageSize", out var values))
        {
            return PagingCursorCodec.ValidatePageSize(null, out effectivePageSize, out error);
        }

        if (values.Count > 1)
        {
            effectivePageSize = 0;
            const string message = "Only a single pageSize query parameter is permitted.";
            error = CreateInvalidPageSizeError(message, ApiContractConstants.FieldErrorCodes.InvalidFormat);
            return false;
        }

        var raw = values[0];
        if (!IsStrictSignedInteger(raw) || !int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
        {
            effectivePageSize = 0;
            var message = $"Page size must be an integer between 1 and {ApiContractConstants.MaxPageSize}.";
            error = CreateInvalidPageSizeError(message, ApiContractConstants.FieldErrorCodes.InvalidFormat);
            return false;
        }

        return PagingCursorCodec.ValidatePageSize(parsed, out effectivePageSize, out error);
    }

    private static bool TryParseCursorQuery(
        IQueryCollection query,
        out JobListCursor? cursor,
        out ApiProblemDetails? error)
    {
        if (!query.TryGetValue("cursor", out var values))
        {
            cursor = null;
            error = null;
            return true;
        }

        if (values.Count > 1)
        {
            cursor = null;
            const string message = "Only a single cursor query parameter is permitted.";
            error = ApiProblemDetailsMapper.Create(
                StatusCodes.Status400BadRequest,
                ApiContractConstants.ErrorCodes.InvalidCursor,
                "Invalid paging cursor",
                message,
                [new ApiFieldError("cursor", ApiContractConstants.FieldErrorCodes.InvalidFormat, message)]);
            return false;
        }

        return PagingCursorCodec.TryDecode(values[0], out cursor, out error);
    }

    private static bool IsStrictSignedInteger(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var start = value[0] == '-' ? 1 : 0;
        if (start >= value.Length)
        {
            return false;
        }

        for (var i = start; i < value.Length; i++)
        {
            if (value[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static ApiProblemDetails CreateInvalidPageSizeError(string message, string fieldCode)
    {
        return ApiProblemDetailsMapper.Create(
            StatusCodes.Status400BadRequest,
            ApiContractConstants.ErrorCodes.InvalidPageSize,
            "Invalid page size",
            message,
            [new ApiFieldError("pageSize", fieldCode, message)]);
    }
}
