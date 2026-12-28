using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Http;

namespace CuttingOptimizer.Web.Jobs;

/// <summary>Outcome category returned by <see cref="JobControlService.SubmitAsync"/>.</summary>
public enum JobControlSubmitKind
{
    Accepted,
    Replay,
    ValidationRejected,
    Conflict,
    Uncertain
}

/// <summary>Result of attempting a manual UI job submission through shared server boundary rules.</summary>
public sealed record JobControlSubmitResult(
    JobControlSubmitKind Kind,
    int? StatusCode,
    JobStatusSnapshot? Snapshot,
    ApiProblemDetails? Problem,
    string? ErrorMessage);

/// <summary>Outcome category returned by <see cref="JobControlService.PollStatusAsync"/>.</summary>
public enum JobControlPollKind
{
    Succeeded,
    TransientFailure,
    NonRetryableClientError
}

/// <summary>Result of polling a single job's durable status.</summary>
public sealed record JobControlPollResult(
    JobControlPollKind Kind,
    int? StatusCode,
    JobStatusSnapshot? Snapshot,
    string? ErrorMessage);

/// <summary>Outcome category returned by <see cref="JobControlService.RequestCancellationAsync"/>.</summary>
public enum JobControlCancelKind
{
    Accepted,
    Failed
}

/// <summary>Result of requesting idempotent durable cancellation for an active job.</summary>
public sealed record JobControlCancelResult(
    JobControlCancelKind Kind,
    int? StatusCode,
    InterruptionRecordOutcome? Outcome,
    JobStatusSnapshot? Snapshot,
    string? ErrorMessage);

/// <summary>
/// Thin Blazor Server adapter that executes each durable job submission, status poll, and cancellation
/// inside a fresh DI scope so no <c>DbContext</c> or scoped port is retained across a circuit lifetime.
/// Reuses the same validation, fingerprinting, preflight, and error-mapping contracts as <c>/api/v1/jobs</c>.
/// </summary>
public sealed class JobControlService
{
    private readonly IServiceScopeFactory _scopeFactory;

    public JobControlService(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public static SubmitJobRequest? TryBuildSubmitRequest(
        ManualDemandSnapshot demandSnapshot,
        SettingsDraftSnapshot settingsSnapshot)
    {
        ArgumentNullException.ThrowIfNull(demandSnapshot);
        ArgumentNullException.ThrowIfNull(settingsSnapshot);

        if (!settingsSnapshot.IsValid || settingsSnapshot.ValidatedDraft is null)
        {
            return null;
        }

        if (!demandSnapshot.IsValid || demandSnapshot.Problem is null)
        {
            return null;
        }

        return BuildSubmitJobRequest(settingsSnapshot.ValidatedDraft, demandSnapshot.Problem);
    }

    public async Task<JobControlSubmitResult> SubmitAsync(
        ManualDemandSnapshot demandSnapshot,
        SettingsDraftSnapshot settingsSnapshot,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(demandSnapshot);
        ArgumentNullException.ThrowIfNull(settingsSnapshot);

        if (IdempotencyKeyRules.Validate(idempotencyKey, out var keyMessage) != IdempotencyKeyValidationStatus.Valid)
        {
            var keyProblem = ApiProblemDetailsMapper.Create(
                StatusCodes.Status400BadRequest,
                ApiContractConstants.ErrorCodes.InvalidIdempotencyKey,
                "Invalid Idempotency-Key",
                keyMessage,
                [new ApiFieldError(ApiContractConstants.IdempotencyKeyHeaderName, ApiContractConstants.FieldErrorCodes.InvalidFormat, keyMessage)]);
            return new JobControlSubmitResult(
                JobControlSubmitKind.ValidationRejected,
                StatusCodes.Status400BadRequest,
                null,
                keyProblem,
                keyMessage);
        }

        var submitRequest = TryBuildSubmitRequest(demandSnapshot, settingsSnapshot);
        if (submitRequest is null)
        {
            return CreateDraftValidationRejected(settingsSnapshot, demandSnapshot);
        }

        return await SubmitAsync(submitRequest, idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JobControlSubmitResult> SubmitAsync(
        SubmitJobRequest submitRequest,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(submitRequest);

        if (IdempotencyKeyRules.Validate(idempotencyKey, out var keyMessage) != IdempotencyKeyValidationStatus.Valid)
        {
            var keyProblem = ApiProblemDetailsMapper.Create(
                StatusCodes.Status400BadRequest,
                ApiContractConstants.ErrorCodes.InvalidIdempotencyKey,
                "Invalid Idempotency-Key",
                keyMessage,
                [new ApiFieldError(ApiContractConstants.IdempotencyKeyHeaderName, ApiContractConstants.FieldErrorCodes.InvalidFormat, keyMessage)]);
            return new JobControlSubmitResult(
                JobControlSubmitKind.ValidationRejected,
                StatusCodes.Status400BadRequest,
                null,
                keyProblem,
                keyMessage);
        }

        // Extract ceiling-independent replay identity before checking current ServerLimits (D1 Option B).
        var identity = JobRequestMapper.TryExtractSubmissionIdentity(submitRequest, idempotencyKey);
        if (!identity.IsSuccess)
        {
            return new JobControlSubmitResult(
                JobControlSubmitKind.ValidationRejected,
                StatusCodes.Status400BadRequest,
                null,
                identity.Error,
                BuildProblemSummary(identity.Error!));
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var serverLimits = scope.ServiceProvider.GetRequiredService<ServerLimits>();
            var trustedOwner = scope.ServiceProvider.GetRequiredService<TrustedOwnerContext>();
            var timeProvider = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            var queryPort = scope.ServiceProvider.GetService<IJobQueryPort>();
            var submissionPort = scope.ServiceProvider.GetService<IJobSubmissionPort>();

            if (queryPort is not null && submissionPort is not null)
            {
                var existing = await queryPort
                    .GetByIdempotencyKeyAsync(identity.IdempotencyKey!, cancellationToken)
                    .ConfigureAwait(false);
                if (existing is not null)
                {
                    var isMatch = string.Equals(existing.RequestFingerprint, identity.Fingerprint!.Value, StringComparison.Ordinal)
                        && string.Equals(existing.Snapshot.TrustedOwner, trustedOwner.OwnerId, StringComparison.Ordinal);

                    var replayResult = isMatch
                        ? new JobAcceptanceResult(JobAcceptanceOutcome.IdempotentReplay, existing.Snapshot)
                        : new JobAcceptanceResult(JobAcceptanceOutcome.IdempotencyConflict, null);

                    return MapAcceptanceResult(replayResult);
                }
            }

            var mapped = JobRequestMapper.ValidateAndMapSubmission(
                submitRequest,
                identity.IdempotencyKey,
                Guid.NewGuid(),
                trustedOwner.OwnerId,
                timeProvider.GetUtcNow().UtcDateTime,
                serverLimits);

            if (!mapped.IsSuccess || mapped.Command is null)
            {
                return new JobControlSubmitResult(
                    JobControlSubmitKind.ValidationRejected,
                    StatusCodes.Status400BadRequest,
                    null,
                    mapped.Error,
                    BuildProblemSummary(mapped.Error!));
            }

            var feasibility = JobSubmissionPreflightValidator.ValidateFreshBarFeasibility(mapped.Command.Problem);
            if (!feasibility.IsSuccess)
            {
                var fieldErrors = new List<ApiFieldError>(feasibility.Errors.Count);
                foreach (var error in feasibility.Errors)
                {
                    if (error.Field.StartsWith("demand[", StringComparison.Ordinal))
                    {
                        fieldErrors.Add(new ApiFieldError(
                            error.Field,
                            ApiContractConstants.FieldErrorCodes.InfeasibleFreshBar,
                            error.Reason));
                    }
                    else
                    {
                        fieldErrors.Add(JobRequestMapper.NormalizeDomainError(error));
                    }
                }

                var problem = ApiProblemDetailsMapper.Create(
                    StatusCodes.Status400BadRequest,
                    ApiContractConstants.ErrorCodes.ValidationFailed,
                    "Validation failed",
                    "One or more request fields are invalid.",
                    fieldErrors);
                return new JobControlSubmitResult(
                    JobControlSubmitKind.ValidationRejected,
                    StatusCodes.Status400BadRequest,
                    null,
                    problem,
                    BuildProblemSummary(problem));
            }

            if (queryPort is null || submissionPort is null)
            {
                var unavailable = ApiProblemDetailsMapper.CreatePersistenceUnavailable();
                return new JobControlSubmitResult(
                    JobControlSubmitKind.Uncertain,
                    unavailable.Status,
                    null,
                    unavailable,
                    unavailable.Detail);
            }

            var acceptance = await submissionPort
                .AcceptAsync(mapped.Command, cancellationToken)
                .ConfigureAwait(false);
            return MapAcceptanceResult(acceptance);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var problem = ApiProblemDetailsMapper.FromException(ex);
            return new JobControlSubmitResult(
                JobControlSubmitKind.Uncertain,
                problem.Status,
                null,
                problem,
                problem.Detail);
        }
    }

    public async Task<JobControlPollResult> PollStatusAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty)
        {
            return new JobControlPollResult(
                JobControlPollKind.NonRetryableClientError,
                StatusCodes.Status400BadRequest,
                null,
                "Job identifier must be a non-empty UUID.");
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var queryPort = scope.ServiceProvider.GetService<IJobQueryPort>();
            if (queryPort is null)
            {
                var unavailable = ApiProblemDetailsMapper.CreatePersistenceUnavailable();
                return new JobControlPollResult(
                    JobControlPollKind.TransientFailure,
                    unavailable.Status,
                    null,
                    unavailable.Detail);
            }

            var snapshot = await queryPort.GetStatusAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                return new JobControlPollResult(
                    JobControlPollKind.NonRetryableClientError,
                    StatusCodes.Status404NotFound,
                    null,
                    "The requested job does not exist.");
            }

            return new JobControlPollResult(
                JobControlPollKind.Succeeded,
                StatusCodes.Status200OK,
                snapshot,
                null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var problem = ApiProblemDetailsMapper.FromException(ex);
            var kind = problem.Status is StatusCodes.Status400BadRequest or StatusCodes.Status404NotFound
                ? JobControlPollKind.NonRetryableClientError
                : JobControlPollKind.TransientFailure;
            return new JobControlPollResult(
                kind,
                problem.Status,
                null,
                problem.Detail);
        }
    }

    public async Task<JobControlCancelResult> RequestCancellationAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty)
        {
            return new JobControlCancelResult(
                JobControlCancelKind.Failed,
                StatusCodes.Status400BadRequest,
                null,
                null,
                "Job identifier must be a non-empty UUID.");
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var cancellationPort = scope.ServiceProvider.GetService<IJobCancellationPort>();
            var queryPort = scope.ServiceProvider.GetService<IJobQueryPort>();
            var timeProvider = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;

            if (cancellationPort is null)
            {
                var unavailable = ApiProblemDetailsMapper.CreatePersistenceUnavailable();
                return new JobControlCancelResult(
                    JobControlCancelKind.Failed,
                    unavailable.Status,
                    null,
                    null,
                    unavailable.Detail);
            }

            var result = await cancellationPort
                .RequestCancellationAsync(jobId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken)
                .ConfigureAwait(false);

            var (statusCode, _, error) = JobResponseMapper.MapCancellation(result);
            if (error is not null)
            {
                JobStatusSnapshot? authoritative = null;
                if (queryPort is not null)
                {
                    try
                    {
                        authoritative = await queryPort.GetStatusAsync(jobId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        // Preserve the cancellation error when a follow-up status read fails.
                    }
                }

                return new JobControlCancelResult(
                    JobControlCancelKind.Failed,
                    statusCode,
                    result.Outcome,
                    authoritative,
                    error.Detail);
            }

            return new JobControlCancelResult(
                JobControlCancelKind.Accepted,
                statusCode,
                result.Outcome,
                result.Snapshot,
                null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var problem = ApiProblemDetailsMapper.FromException(ex);
            return new JobControlCancelResult(
                JobControlCancelKind.Failed,
                problem.Status,
                null,
                null,
                problem.Detail);
        }
    }

    private static SubmitJobRequest BuildSubmitJobRequest(
        ValidatedSettingsDraft settingsDraft,
        CuttingProblem problem)
    {
        var unit = settingsDraft.Unit;
        var settings = settingsDraft.Settings;

        RequestedExecutionLimitsRequest? requestedLimits = null;
        if (settingsDraft.RequestedLimits is { } limits)
        {
            requestedLimits = new RequestedExecutionLimitsRequest(
                limits.CandidateEvaluations,
                limits.ExecutionTime.ToString("c", System.Globalization.CultureInfo.InvariantCulture));
        }

        var settingsRequest = new JobSettingsRequest(
            StockLength: FormatLengthInUnit(settings.StockLength, unit),
            BladeWidth: FormatLengthInUnit(settings.BladeWidth, unit),
            KerfAccountingMode: settings.KerfAccountingMode.ToString(),
            ActualCutBoundaryPolicy: settings.BoundaryPolicy.ToString(),
            StartTrim: FormatLengthInUnit(settings.StartTrim, unit),
            EndTrim: FormatLengthInUnit(settings.EndTrim, unit),
            MinReusableRemnant: FormatLengthInUnit(settings.MinimumReusableLength, unit),
            Objective: settings.Objective.ToString(),
            RequestedLimits: requestedLimits);

        var demandRows = new DemandRowRequest[problem.Pieces.Count];
        for (var i = 0; i < problem.Pieces.Count; i++)
        {
            var piece = problem.Pieces[i];
            demandRows[i] = new DemandRowRequest(
                LineId: piece.LineId,
                Length: FormatLengthInUnit(piece.Length, unit),
                Quantity: piece.Quantity);
        }

        return new SubmitJobRequest(
            SchemaVersion: ApiContractConstants.SchemaVersion,
            Unit: unit.Symbol,
            Material: problem.Material,
            Profile: problem.Profile,
            Settings: settingsRequest,
            Demand: Array.AsReadOnly(demandRows));
    }

    private static string FormatLengthInUnit(Length length, LengthUnit unit)
    {
        return LengthOperations.Format(LengthOperations.WithDisplayUnit(length, unit));
    }

    private static JobControlSubmitResult CreateDraftValidationRejected(
        SettingsDraftSnapshot settingsSnapshot,
        ManualDemandSnapshot demandSnapshot)
    {
        var fieldErrors = new List<ApiFieldError>();
        foreach (var error in settingsSnapshot.Errors)
        {
            fieldErrors.Add(new ApiFieldError(
                error.Field,
                ApiContractConstants.FieldErrorCodes.InvalidFormat,
                error.Message));
        }

        foreach (var error in demandSnapshot.Errors)
        {
            fieldErrors.Add(new ApiFieldError(
                error.Field,
                ApiContractConstants.FieldErrorCodes.InvalidFormat,
                error.Message));
        }

        const string detail = "Fix the highlighted settings and demand validation errors before submitting.";
        var problem = ApiProblemDetailsMapper.Create(
            StatusCodes.Status400BadRequest,
            ApiContractConstants.ErrorCodes.ValidationFailed,
            "Validation failed",
            detail,
            fieldErrors);
        return new JobControlSubmitResult(
            JobControlSubmitKind.ValidationRejected,
            StatusCodes.Status400BadRequest,
            null,
            problem,
            BuildProblemSummary(problem));
    }

    private static JobControlSubmitResult MapAcceptanceResult(JobAcceptanceResult acceptance)
    {
        var (statusCode, body, error) = JobResponseMapper.MapSubmission(acceptance);
        if (error is not null)
        {
            var kind = statusCode == StatusCodes.Status409Conflict
                ? JobControlSubmitKind.Conflict
                : JobControlSubmitKind.Uncertain;
            return new JobControlSubmitResult(
                kind,
                statusCode,
                null,
                error,
                error.Detail);
        }

        return new JobControlSubmitResult(
            body!.IsIdempotentReplay ? JobControlSubmitKind.Replay : JobControlSubmitKind.Accepted,
            statusCode,
            acceptance.Snapshot,
            null,
            null);
    }

    private static string BuildProblemSummary(ApiProblemDetails problem)
    {
        if (problem.Errors.Count == 0)
        {
            return problem.Detail;
        }

        return $"{problem.Detail} ({problem.Errors.Count} field issue(s)).";
    }
}
