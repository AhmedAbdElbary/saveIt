using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Composes shared fresh-bar accounting validation with structurally validated problems (TA-015).</summary>
public static class JobSubmissionPreflightValidator
{
    /// <summary>
    /// Verifies every demanded piece row fits on a fresh bar under the configured trims, blade width,
    /// kerf accounting mode, and boundary policy without invoking an optimizer or creating job/usage rows.
    /// </summary>
    public static CreationResult<CuttingProblem> ValidateFreshBarFeasibility(CuttingProblem? problem)
    {
        if (problem is null)
        {
            return CreationResult<CuttingProblem>.Failure([new ValidationError("problem", "Cutting problem is required.")]);
        }

        var errors = new List<ValidationError>();
        for (var i = 0; i < problem.Pieces.Count; i++)
        {
            var piece = problem.Pieces[i];
            var evaluation = CuttingBar.EvaluateFreshBar(problem.Settings, piece.Length);
            if (!evaluation.IsSuccess)
            {
                errors.AddRange(evaluation.Errors);
                continue;
            }

            if (evaluation.Value is not null && evaluation.Value.IsFeasible)
            {
                continue;
            }

            var field = $"demand[{i}].length";
            var reason = evaluation.Value?.FailureReason == PlacementFailureReason.FullKerfDoesNotFit
                ? "Piece does not fit on a fresh bar with the required full kerf under the selected policy."
                : "Piece exceeds the usable length of a fresh bar after trims.";
            errors.Add(new ValidationError(field, reason));
        }

        return errors.Count == 0
            ? CreationResult<CuttingProblem>.Success(problem)
            : CreationResult<CuttingProblem>.Failure(errors);
    }
}

/// <summary>Immutable input request for preflight validation and durable job acceptance.</summary>
public sealed class JobSubmissionRequest
{
    public JobSubmissionRequest(
        Guid jobId,
        string idempotencyKey,
        string trustedOwner,
        string? material,
        string? profile,
        CuttingSettings? settings,
        IEnumerable<RequiredPiece?>? pieces,
        RequestedExecutionLimits? requestedLimits,
        DateTime submittedAtUtc,
        int schemaVersion = RequestFingerprintCalculator.SupportedSchemaVersion)
    {
        JobId = JobContractGuards.RequireNonEmpty(jobId, nameof(jobId));
        IdempotencyKey = idempotencyKey ?? string.Empty;
        TrustedOwner = JobContractGuards.RequireNonBlank(trustedOwner, nameof(trustedOwner));
        Material = material;
        Profile = profile;
        Settings = settings;
        Pieces = pieces;
        RequestedLimits = requestedLimits;
        SubmittedAtUtc = JobContractGuards.RequireUtc(submittedAtUtc, nameof(submittedAtUtc));
        SchemaVersion = schemaVersion;
    }

    public Guid JobId { get; }

    public string IdempotencyKey { get; }

    public string TrustedOwner { get; }

    public string? Material { get; }

    public string? Profile { get; }

    public CuttingSettings? Settings { get; }

    public IEnumerable<RequiredPiece?>? Pieces { get; }

    public RequestedExecutionLimits? RequestedLimits { get; }

    public DateTime SubmittedAtUtc { get; }

    public int SchemaVersion { get; }
}

/// <summary>Outcome of preflight validation and durable idempotent job submission.</summary>
public enum JobSubmissionOutcome
{
    Accepted,
    IdempotentReplay,
    IdempotencyConflict,
    ValidationFailed
}

/// <summary>Result of validating and submitting a cutting optimization job without throwing for validation or conflict paths.</summary>
public sealed class JobSubmissionResult
{
    private JobSubmissionResult(
        JobSubmissionOutcome outcome,
        JobStatusSnapshot? snapshot,
        IReadOnlyList<ValidationError> errors)
    {
        Outcome = outcome;
        Snapshot = snapshot;
        Errors = errors;
    }

    public JobSubmissionOutcome Outcome { get; }

    public JobStatusSnapshot? Snapshot { get; }

    public IReadOnlyList<ValidationError> Errors { get; }

    public bool IsSuccess
    {
        get { return Outcome is JobSubmissionOutcome.Accepted or JobSubmissionOutcome.IdempotentReplay; }
    }

    public static JobSubmissionResult FromAcceptance(JobAcceptanceResult acceptance)
    {
        ArgumentNullException.ThrowIfNull(acceptance);

        var outcome = acceptance.Outcome switch
        {
            JobAcceptanceOutcome.Accepted => JobSubmissionOutcome.Accepted,
            JobAcceptanceOutcome.IdempotentReplay => JobSubmissionOutcome.IdempotentReplay,
            JobAcceptanceOutcome.IdempotencyConflict => JobSubmissionOutcome.IdempotencyConflict,
            _ => throw new ArgumentOutOfRangeException(nameof(acceptance), acceptance.Outcome, "Unsupported job acceptance outcome.")
        };

        return new JobSubmissionResult(outcome, acceptance.Snapshot, Array.Empty<ValidationError>());
    }

    public static JobSubmissionResult ValidationFailed(IReadOnlyList<ValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("Validation failure must include at least one error.", nameof(errors));
        }

        return new JobSubmissionResult(
            JobSubmissionOutcome.ValidationFailed,
            null,
            Array.AsReadOnly(errors.ToArray()));
    }
}

/// <summary>
/// Composes structural validation, explicit server ceilings, TA-015 fresh-bar feasibility,
/// and ceiling-independent request fingerprinting before calling <see cref="IJobSubmissionPort"/>.
/// </summary>
public sealed class JobSubmissionService
{
    private readonly IJobSubmissionPort _submissionPort;
    private readonly ServerLimits _serverLimits;

    public JobSubmissionService(IJobSubmissionPort submissionPort, ServerLimits serverLimits)
    {
        _submissionPort = submissionPort ?? throw new ArgumentNullException(nameof(submissionPort));
        _serverLimits = serverLimits ?? throw new ArgumentNullException(nameof(serverLimits));
    }

    public async Task<JobSubmissionResult> SubmitAsync(
        JobSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var errors = new List<ValidationError>();
        if (IdempotencyKeyRules.Validate(request.IdempotencyKey, out var keyError) != IdempotencyKeyValidationStatus.Valid)
        {
            errors.Add(new ValidationError("Idempotency-Key", keyError));
        }

        if (request.SchemaVersion != RequestFingerprintCalculator.SupportedSchemaVersion)
        {
            errors.Add(new ValidationError(
                "schemaVersion",
                $"Only schema version {RequestFingerprintCalculator.SupportedSchemaVersion} is supported."));
        }

        var problemResult = CuttingProblemFactory.Create(
            request.Material,
            request.Profile,
            request.Settings,
            request.Pieces,
            _serverLimits.Demand);
        if (!problemResult.IsSuccess)
        {
            errors.AddRange(problemResult.Errors);
        }

        var limitsResult = EffectiveExecutionLimits.Create(request.RequestedLimits, _serverLimits);
        if (!limitsResult.IsSuccess)
        {
            errors.AddRange(limitsResult.Errors);
        }

        if (problemResult.IsSuccess && problemResult.Value is not null)
        {
            var feasibilityResult = JobSubmissionPreflightValidator.ValidateFreshBarFeasibility(problemResult.Value);
            if (!feasibilityResult.IsSuccess)
            {
                errors.AddRange(feasibilityResult.Errors);
            }
        }

        if (errors.Count != 0 || problemResult.Value is null || limitsResult.Value is null)
        {
            return JobSubmissionResult.ValidationFailed(errors);
        }

        var problem = problemResult.Value;
        var effectiveLimits = limitsResult.Value;
        var fingerprint = RequestFingerprintCalculator.Compute(problem, request.RequestedLimits, request.SchemaVersion);
        var command = new JobSubmissionCommand(
            request.JobId,
            request.IdempotencyKey,
            fingerprint.Value,
            request.TrustedOwner,
            problem,
            effectiveLimits,
            request.SubmittedAtUtc);

        var acceptance = await _submissionPort.AcceptAsync(command, cancellationToken).ConfigureAwait(false);
        return JobSubmissionResult.FromAcceptance(acceptance);
    }
}
