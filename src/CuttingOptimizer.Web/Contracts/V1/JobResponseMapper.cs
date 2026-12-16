using System.Globalization;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Shared.Contracts.V1;

namespace CuttingOptimizer.Web.Contracts.V1;

/// <summary>Maps Application job lifecycle snapshots, committed results, usage audits, and errors to v1 DTOs.</summary>
public static class JobResponseMapper
{
    public static (int StatusCode, JobSubmissionResponse? Body, ApiProblemDetails? Error) MapSubmission(JobAcceptanceResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Outcome == JobAcceptanceOutcome.IdempotencyConflict)
        {
            return (409, null, CreateProblem(409, ApiContractConstants.ErrorCodes.IdempotencyKeyConflict,
                "Idempotency-Key conflict", "The supplied Idempotency-Key was previously used with a different request."));
        }
        var s = result.Snapshot ?? throw new InvalidOperationException("Accepted or replayed result requires a status snapshot.");
        return (202, new JobSubmissionResponse(ApiContractConstants.SchemaVersion, s.JobId, s.Status.ToString(), result.Outcome == JobAcceptanceOutcome.IdempotentReplay, s.CreatedAtUtc), null);
    }

    public static JobStatusResponse MapStatus(JobStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var cancelledAt = snapshot.PendingInterruption is { Kind: JobInterruptionKind.Cancellation } interruption ? interruption.RecordedAtUtc : (DateTime?)null;
        return new JobStatusResponse(ApiContractConstants.SchemaVersion, snapshot.JobId, snapshot.Status.ToString(), snapshot.CreatedAtUtc, snapshot.UpdatedAtUtc,
            snapshot.CompletedAtUtc, cancelledAt, snapshot.CommittedTerminationReason?.ToString(), snapshot.RawSolverTerminationReason?.ToString(),
            snapshot.FailureReason?.ToString(), snapshot.HasRetainedPlan, snapshot.AttemptCount);
    }

    public static JobListResponse MapList(JobListPage page, int effectivePageSize)
    {
        ArgumentNullException.ThrowIfNull(page);
        var items = Array.AsReadOnly(page.Items.Select(static s => new JobSummaryResponse(
            s.JobId, s.Status.ToString(), s.Material, s.Profile, s.ExpandedPieceCount, s.CommittedTerminationReason?.ToString(),
            s.FailureReason?.ToString(), s.AttemptCount, s.HasRetainedPlan, s.CreatedAtUtc, s.UpdatedAtUtc, s.CompletedAtUtc)).ToArray());
        return new JobListResponse(ApiContractConstants.SchemaVersion, items, effectivePageSize, page.HasMore, page.HasMore && page.NextCursor is not null ? PagingCursorCodec.Encode(page.NextCursor) : null);
    }

    public static (int StatusCode, JobCancellationResponse? Body, ApiProblemDetails? Error) MapCancellation(InterruptionRecordResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Outcome == InterruptionRecordOutcome.NotFound) { return (404, null, CreateProblem(404, ApiContractConstants.ErrorCodes.JobNotFound, "Job not found", "The requested job does not exist.")); }
        if (result.Outcome == InterruptionRecordOutcome.FenceOrLeaseInvalid) { return (409, null, CreateProblem(409, ApiContractConstants.ErrorCodes.JobStateConflict, "Job state conflict", "The job lease or fence state prevented immediate cancellation convergence.")); }
        var s = result.Snapshot ?? throw new InvalidOperationException("Cancellation response requires a status snapshot.");
        var cancelledAt = s.PendingInterruption is { Kind: JobInterruptionKind.Cancellation } interruption ? interruption.RecordedAtUtc : (DateTime?)null;
        return (200, new JobCancellationResponse(ApiContractConstants.SchemaVersion, s.JobId, result.Outcome.ToString(), s.Status.ToString(), s.CommittedTerminationReason?.ToString(), cancelledAt, s.CompletedAtUtc), null);
    }

    public static (int StatusCode, JobResultResponse? Body, ApiProblemDetails? Error) MapResult(CommittedJobResultReadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        switch (outcome.Availability)
        {
            case CommittedJobResultAvailability.NotFound: return (404, null, CreateProblem(404, ApiContractConstants.ErrorCodes.JobNotFound, "Job not found", "The requested job does not exist."));
            case CommittedJobResultAvailability.NotTerminal: return (409, null, CreateProblem(409, ApiContractConstants.ErrorCodes.JobNotTerminal, "Job not terminal", "Result is unavailable until the job reaches a terminal state."));
            case CommittedJobResultAvailability.TerminalWithoutPlan: return (404, null, CreateProblem(404, ApiContractConstants.ErrorCodes.ResultNotAvailable, "Result not available", $"Terminal job ({outcome.CurrentStatus}) completed without a retained feasible plan."));
        }
        var c = outcome.Result!; var p = c.Plan; var u = p.Settings.Unit ?? throw new InvalidOperationException("Plan settings must carry an explicit display unit.");
        var settings = new EffectiveSettingsResponse(u.Symbol, ToLength(p.Settings.StockLength, u), ToLength(p.Settings.BladeWidth, u), p.Settings.KerfAccountingMode.ToString(),
            p.Settings.BoundaryPolicy.ToString(), ToLength(p.Settings.StartTrim, u), ToLength(p.Settings.EndTrim, u), ToLength(p.Settings.MinimumReusableLength, u), p.Settings.Objective.ToString());
        var limits = new EffectiveExecutionLimitsResponse(c.EffectiveLimits.CandidateEvaluations, c.EffectiveLimits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture));
        var demand = Array.AsReadOnly(p.Pieces.OrderBy(static x => x.LineId, StringComparer.Ordinal).Select(x => new DemandRowResponse(x.LineId!, ToLength(x.Length, u), x.Quantity)).ToArray());
        var bars = Array.AsReadOnly(p.Bars.Select(b => new CuttingPlanBarResponse(b.BarIndex, ToLength(b.Accounting.StockLength, u), ToLength(b.Accounting.StartTrim, u),
            ToLength(b.Accounting.EndTrim, u), ToLength(b.Accounting.UsableLength, u), ToLength(b.Accounting.PiecesLength, u), ToLength(b.Accounting.AccountedKerf, u),
            ToLength(b.Accounting.RemainingLength, u), ToLength(b.Accounting.ReusableRemnantLength, u), ToLength(b.Accounting.ScrapLength, u), ToLength(b.Accounting.DiscardedLength, u),
            Array.AsReadOnly(b.Placements.Select(pl => new PlacedPieceResponse(pl.LineId, pl.InstanceIndex, ToLength(pl.Length, u), ToLength(pl.AccountedKerf, u))).ToArray()))).ToArray());
        var t = p.Totals;
        var totals = new CuttingPlanTotalsResponse(t.UsedBarCount, t.TotalPieceCount, t.TotalStockInternalUnits, t.TotalStartTrimInternalUnits, t.TotalEndTrimInternalUnits,
            t.TotalTrimsInternalUnits, t.TotalPiecesInternalUnits, t.TotalAccountedKerfInternalUnits, t.TotalRemainingInternalUnits, t.TotalReusableRemnantInternalUnits, t.TotalScrapInternalUnits, t.TotalDiscardedInternalUnits);
        return (200, new JobResultResponse(ApiContractConstants.SchemaVersion, c.JobId, c.Status.ToString(), c.CommittedTerminationReason.ToString(), c.RawSolverTerminationReason?.ToString(),
            p.AlgorithmName, p.AlgorithmVersion, p.OptimalityProven, p.Material, p.Profile, u.Symbol, settings, limits, demand, bars, totals), null);
    }

    public static JobUsageAuditResponse MapUsageAudit(JobUsageAudit audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        var limits = new EffectiveExecutionLimitsResponse(audit.EffectiveLimits.CandidateEvaluations, audit.EffectiveLimits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture));
        var attempts = Array.AsReadOnly(audit.Attempts.Select(static a => new JobAttemptAuditResponse(
            a.AttemptId, a.AttemptNumber, a.FenceToken, a.Status.ToString(), a.ExecutionEvidence.ToString(), a.ClaimedAtUtc, a.StartedAtUtc, a.ClosedAtUtc,
            a.ExecutionDuration?.ToString("c", CultureInfo.InvariantCulture), a.RawSolverTerminationReason?.ToString(), a.AlgorithmName, a.AlgorithmVersion, a.FailureDetail)).ToArray());
        return new JobUsageAuditResponse(ApiContractConstants.SchemaVersion, audit.JobId, audit.IsUsageEligible, audit.InitialStartCommittedAtUtc, audit.TrustedOwner, audit.ExpandedPieceCount,
            audit.Status.ToString(), audit.CommittedTerminationReason?.ToString(), audit.RawSolverTerminationReason?.ToString(), audit.FailureReason?.ToString(),
            audit.AlgorithmName, audit.AlgorithmVersion, limits, audit.CreatedAtUtc, audit.CompletedAtUtc, attempts);
    }

    public static ApiProblemDetails CreateProblem(
        int status, string errorCode, string title, string detail, IReadOnlyList<ApiFieldError>? errors = null, string? instance = null, string? traceId = null)
    {
        return new ApiProblemDetails($"{ApiContractConstants.ErrorTypePrefix}{errorCode}", title, status, detail, instance,
            ApiContractConstants.SchemaVersion, errorCode, errors is null ? Array.Empty<ApiFieldError>() : Array.AsReadOnly(errors.ToArray()), traceId);
    }

    private static LengthValueResponse ToLength(Length length, LengthUnit unit)
    {
        var withUnit = LengthOperations.WithDisplayUnit(length, unit);
        return new LengthValueResponse(withUnit.InternalValue, LengthOperations.Format(withUnit));
    }
}
