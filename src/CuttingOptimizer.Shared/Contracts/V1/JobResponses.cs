using System.Text.Json.Serialization;

namespace CuttingOptimizer.Shared.Contracts.V1;

/// <summary>Lossless stored internal length paired with exact formatted display text in the job's unit.</summary>
public sealed record LengthValueResponse(
    [property: JsonPropertyName("internalUnits")] long InternalUnits, [property: JsonPropertyName("displayValue")] string DisplayValue);

/// <summary>Effective execution limits resolved and persisted for a job.</summary>
public sealed record EffectiveExecutionLimitsResponse(
    [property: JsonPropertyName("candidateEvaluations")] long CandidateEvaluations, [property: JsonPropertyName("executionTime")] string ExecutionTime);

/// <summary>202 Accepted response envelope for durable job submission and idempotent replay.</summary>
public sealed record JobSubmissionResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion, [property: JsonPropertyName("jobId")] Guid JobId,
    [property: JsonPropertyName("status")] string Status, [property: JsonPropertyName("isIdempotentReplay")] bool IsIdempotentReplay, [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc);

/// <summary>Persisted job status polling envelope aligned to <c>JobStatusSnapshot</c>.</summary>
public sealed record JobStatusResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion, [property: JsonPropertyName("jobId")] Guid JobId, [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc, [property: JsonPropertyName("updatedAtUtc")] DateTime UpdatedAtUtc, [property: JsonPropertyName("completedAtUtc")] DateTime? CompletedAtUtc,
    [property: JsonPropertyName("cancellationRequestedAtUtc")] DateTime? CancellationRequestedAtUtc, [property: JsonPropertyName("terminationReason")] string? TerminationReason,
    [property: JsonPropertyName("solverTerminationReason")] string? SolverTerminationReason, [property: JsonPropertyName("failureReason")] string? FailureReason,
    [property: JsonPropertyName("hasRetainedPlan")] bool HasRetainedPlan, [property: JsonPropertyName("attemptCount")] int AttemptCount);

/// <summary>Lightweight summary row returned in bounded job list pages.</summary>
public sealed record JobSummaryResponse(
    [property: JsonPropertyName("jobId")] Guid JobId, [property: JsonPropertyName("status")] string Status, [property: JsonPropertyName("material")] string Material,
    [property: JsonPropertyName("profile")] string Profile, [property: JsonPropertyName("expandedPieceCount")] long ExpandedPieceCount, [property: JsonPropertyName("terminationReason")] string? TerminationReason,
    [property: JsonPropertyName("failureReason")] string? FailureReason, [property: JsonPropertyName("attemptCount")] int AttemptCount, [property: JsonPropertyName("hasRetainedPlan")] bool HasRetainedPlan,
    [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc, [property: JsonPropertyName("updatedAtUtc")] DateTime UpdatedAtUtc, [property: JsonPropertyName("completedAtUtc")] DateTime? CompletedAtUtc);

/// <summary>Bounded cursor-paginated job listing envelope.</summary>
public sealed record JobListResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion, [property: JsonPropertyName("items")] IReadOnlyList<JobSummaryResponse> Items,
    [property: JsonPropertyName("pageSize")] int PageSize, [property: JsonPropertyName("hasMore")] bool HasMore, [property: JsonPropertyName("nextCursor")] string? NextCursor);

/// <summary>Idempotent job cancellation response distinguishing pending vs finalized states.</summary>
public sealed record JobCancellationResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion, [property: JsonPropertyName("jobId")] Guid JobId, [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("status")] string Status, [property: JsonPropertyName("terminationReason")] string? TerminationReason,
    [property: JsonPropertyName("cancellationRequestedAtUtc")] DateTime? CancellationRequestedAtUtc, [property: JsonPropertyName("completedAtUtc")] DateTime? CompletedAtUtc);

/// <summary>Immutable effective cutting settings persisted with a job result.</summary>
public sealed record EffectiveSettingsResponse(
    [property: JsonPropertyName("unit")] string Unit, [property: JsonPropertyName("stockLength")] LengthValueResponse StockLength, [property: JsonPropertyName("bladeWidth")] LengthValueResponse BladeWidth,
    [property: JsonPropertyName("kerfAccountingMode")] string KerfAccountingMode, [property: JsonPropertyName("actualCutBoundaryPolicy")] string ActualCutBoundaryPolicy,
    [property: JsonPropertyName("startTrim")] LengthValueResponse StartTrim, [property: JsonPropertyName("endTrim")] LengthValueResponse EndTrim,
    [property: JsonPropertyName("minReusableRemnant")] LengthValueResponse MinReusableRemnant, [property: JsonPropertyName("objective")] string Objective);

/// <summary>Preserved demanded piece row in a committed result.</summary>
public sealed record DemandRowResponse([property: JsonPropertyName("lineId")] string LineId, [property: JsonPropertyName("length")] LengthValueResponse Length, [property: JsonPropertyName("quantity")] long Quantity);

/// <summary>Single placed piece instance on a used bar.</summary>
public sealed record PlacedPieceResponse(
    [property: JsonPropertyName("lineId")] string LineId, [property: JsonPropertyName("instanceIndex")] long InstanceIndex,
    [property: JsonPropertyName("length")] LengthValueResponse Length, [property: JsonPropertyName("accountedKerf")] LengthValueResponse AccountedKerf);

/// <summary>Used stock bar with ordered allocations and replayed accounting.</summary>
public sealed record CuttingPlanBarResponse(
    [property: JsonPropertyName("barIndex")] int BarIndex, [property: JsonPropertyName("stockLength")] LengthValueResponse StockLength, [property: JsonPropertyName("startTrim")] LengthValueResponse StartTrim,
    [property: JsonPropertyName("endTrim")] LengthValueResponse EndTrim, [property: JsonPropertyName("usableLength")] LengthValueResponse UsableLength, [property: JsonPropertyName("piecesLength")] LengthValueResponse PiecesLength,
    [property: JsonPropertyName("accountedKerf")] LengthValueResponse AccountedKerf, [property: JsonPropertyName("remainingLength")] LengthValueResponse RemainingLength,
    [property: JsonPropertyName("reusableRemnantLength")] LengthValueResponse ReusableRemnantLength, [property: JsonPropertyName("scrapLength")] LengthValueResponse ScrapLength,
    [property: JsonPropertyName("discardedLength")] LengthValueResponse DiscardedLength, [property: JsonPropertyName("placements")] IReadOnlyList<PlacedPieceResponse> Placements);

/// <summary>Aggregate plan totals in exact internal units (1,600 per mm).</summary>
public sealed record CuttingPlanTotalsResponse(
    [property: JsonPropertyName("usedBarCount")] int UsedBarCount, [property: JsonPropertyName("totalPieceCount")] long TotalPieceCount, [property: JsonPropertyName("totalStockInternalUnits")] long TotalStockInternalUnits,
    [property: JsonPropertyName("totalStartTrimInternalUnits")] long TotalStartTrimInternalUnits, [property: JsonPropertyName("totalEndTrimInternalUnits")] long TotalEndTrimInternalUnits,
    [property: JsonPropertyName("totalTrimsInternalUnits")] long TotalTrimsInternalUnits, [property: JsonPropertyName("totalPiecesInternalUnits")] long TotalPiecesInternalUnits,
    [property: JsonPropertyName("totalAccountedKerfInternalUnits")] long TotalAccountedKerfInternalUnits, [property: JsonPropertyName("totalRemainingInternalUnits")] long TotalRemainingInternalUnits,
    [property: JsonPropertyName("totalReusableRemnantInternalUnits")] long TotalReusableRemnantInternalUnits, [property: JsonPropertyName("totalScrapInternalUnits")] long TotalScrapInternalUnits,
    [property: JsonPropertyName("totalDiscardedInternalUnits")] long TotalDiscardedInternalUnits);

/// <summary>Committed terminal optimization result envelope.</summary>
public sealed record JobResultResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion, [property: JsonPropertyName("jobId")] Guid JobId, [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("terminationReason")] string TerminationReason, [property: JsonPropertyName("solverTerminationReason")] string? SolverTerminationReason,
    [property: JsonPropertyName("algorithmName")] string AlgorithmName, [property: JsonPropertyName("algorithmVersion")] string AlgorithmVersion, [property: JsonPropertyName("optimalityProven")] bool OptimalityProven,
    [property: JsonPropertyName("material")] string Material, [property: JsonPropertyName("profile")] string Profile, [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("effectiveSettings")] EffectiveSettingsResponse EffectiveSettings, [property: JsonPropertyName("effectiveLimits")] EffectiveExecutionLimitsResponse EffectiveLimits,
    [property: JsonPropertyName("demand")] IReadOnlyList<DemandRowResponse> Demand, [property: JsonPropertyName("bars")] IReadOnlyList<CuttingPlanBarResponse> Bars, [property: JsonPropertyName("totals")] CuttingPlanTotalsResponse Totals);

/// <summary>Per-attempt execution audit row preserving unknown execution evidence honestly.</summary>
public sealed record JobAttemptAuditResponse(
    [property: JsonPropertyName("attemptId")] Guid AttemptId, [property: JsonPropertyName("attemptNumber")] int AttemptNumber, [property: JsonPropertyName("fenceToken")] long FenceToken,
    [property: JsonPropertyName("status")] string Status, [property: JsonPropertyName("executionEvidence")] string ExecutionEvidence, [property: JsonPropertyName("claimedAtUtc")] DateTime ClaimedAtUtc,
    [property: JsonPropertyName("startedAtUtc")] DateTime? StartedAtUtc, [property: JsonPropertyName("closedAtUtc")] DateTime? ClosedAtUtc, [property: JsonPropertyName("executionDuration")] string? ExecutionDuration,
    [property: JsonPropertyName("rawSolverTerminationReason")] string? RawSolverTerminationReason, [property: JsonPropertyName("algorithmName")] string? AlgorithmName,
    [property: JsonPropertyName("algorithmVersion")] string? AlgorithmVersion, [property: JsonPropertyName("failureDetail")] string? FailureDetail);

/// <summary>Internal authoritative logical-job usage and attempt audit envelope.</summary>
public sealed record JobUsageAuditResponse(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion, [property: JsonPropertyName("jobId")] Guid JobId, [property: JsonPropertyName("isEligible")] bool IsEligible,
    [property: JsonPropertyName("eligibleRecordedAtUtc")] DateTime? EligibleRecordedAtUtc, [property: JsonPropertyName("ownerId")] string OwnerId, [property: JsonPropertyName("expandedPieceCount")] long ExpandedPieceCount,
    [property: JsonPropertyName("status")] string Status, [property: JsonPropertyName("terminationReason")] string? TerminationReason, [property: JsonPropertyName("solverTerminationReason")] string? SolverTerminationReason,
    [property: JsonPropertyName("failureReason")] string? FailureReason, [property: JsonPropertyName("algorithmName")] string? AlgorithmName, [property: JsonPropertyName("algorithmVersion")] string? AlgorithmVersion,
    [property: JsonPropertyName("effectiveLimits")] EffectiveExecutionLimitsResponse EffectiveLimits, [property: JsonPropertyName("createdAtUtc")] DateTime CreatedAtUtc,
    [property: JsonPropertyName("completedAtUtc")] DateTime? CompletedAtUtc, [property: JsonPropertyName("attempts")] IReadOnlyList<JobAttemptAuditResponse> Attempts);
