using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Entities;
using CuttingOptimizer.Persistence.Serialization;
using Microsoft.EntityFrameworkCore;

namespace CuttingOptimizer.Persistence.Jobs;

/// <summary>PostgreSQL 18 EF Core read adapter implementing <see cref="IJobQueryPort"/> without tracking or lifecycle mutations.</summary>
public sealed class PostgreSqlJobQueryPort : IJobQueryPort
{
    private readonly CuttingOptimizerDbContext _dbContext;

    public PostgreSqlJobQueryPort(CuttingOptimizerDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public async Task<JobIdempotencyLookupResult?> GetByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(idempotencyKey))
        {
            throw new ArgumentException("Idempotency key must not be null or empty.", nameof(idempotencyKey));
        }

        var row = await _dbContext.Jobs
            .AsNoTracking()
            .Where(job => job.IdempotencyKey == idempotencyKey)
            .Select(static job => new
            {
                job.RequestFingerprint,
                job.JobId,
                job.TrustedOwner,
                job.Status,
                job.PendingInterruptionKind,
                job.PendingInterruptionAtUtc,
                job.CommittedTerminationReason,
                job.RawSolverTerminationReason,
                job.FailureReason,
                job.InitialStartCommittedAtUtc,
                job.AttemptCount,
                job.HasRetainedPlan,
                job.CreatedAtUtc,
                job.UpdatedAtUtc,
                job.CompletedAtUtc
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var pendingInterruption = BuildPendingInterruption(row.PendingInterruptionKind, row.PendingInterruptionAtUtc, row.JobId);

        var snapshot = new JobStatusSnapshot(
            row.JobId,
            row.TrustedOwner,
            row.Status,
            pendingInterruption,
            row.CommittedTerminationReason,
            row.RawSolverTerminationReason,
            row.FailureReason,
            row.InitialStartCommittedAtUtc.HasValue,
            row.AttemptCount,
            row.HasRetainedPlan,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.CompletedAtUtc);

        return new JobIdempotencyLookupResult(row.RequestFingerprint, snapshot);
    }

    public async Task<JobStatusSnapshot?> GetStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var row = await _dbContext.Jobs
            .AsNoTracking()
            .Where(job => job.JobId == jobId)
            .Select(static job => new
            {
                job.JobId,
                job.TrustedOwner,
                job.Status,
                job.PendingInterruptionKind,
                job.PendingInterruptionAtUtc,
                job.CommittedTerminationReason,
                job.RawSolverTerminationReason,
                job.FailureReason,
                job.InitialStartCommittedAtUtc,
                job.AttemptCount,
                job.HasRetainedPlan,
                job.CreatedAtUtc,
                job.UpdatedAtUtc,
                job.CompletedAtUtc
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var pendingInterruption = BuildPendingInterruption(row.PendingInterruptionKind, row.PendingInterruptionAtUtc, row.JobId);

        return new JobStatusSnapshot(
            row.JobId,
            row.TrustedOwner,
            row.Status,
            pendingInterruption,
            row.CommittedTerminationReason,
            row.RawSolverTerminationReason,
            row.FailureReason,
            row.InitialStartCommittedAtUtc.HasValue,
            row.AttemptCount,
            row.HasRetainedPlan,
            row.CreatedAtUtc,
            row.UpdatedAtUtc,
            row.CompletedAtUtc);
    }

    public async Task<JobListPage> ListJobsAsync(JobListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var fetchCount = checked(query.PageSize + 1);
        IQueryable<JobEntity> jobs = _dbContext.Jobs.AsNoTracking();

        if (query.After is not null)
        {
            var cursorCreatedAt = query.After.CreatedAtUtc;
            var cursorJobId = query.After.JobId;
            jobs = jobs.Where(job =>
                EF.Functions.LessThan(
                    ValueTuple.Create(job.CreatedAtUtc, job.JobId),
                    ValueTuple.Create(cursorCreatedAt, cursorJobId)));
        }

        var rows = await jobs
            .OrderByDescending(static job => job.CreatedAtUtc)
            .ThenByDescending(static job => job.JobId)
            .Take(fetchCount)
            .Select(static job => new
            {
                job.JobId,
                job.TrustedOwner,
                job.Material,
                job.Profile,
                job.ExpandedPieceCount,
                job.Status,
                job.CommittedTerminationReason,
                job.FailureReason,
                job.InitialStartCommittedAtUtc,
                job.AttemptCount,
                job.HasRetainedPlan,
                job.CreatedAtUtc,
                job.UpdatedAtUtc,
                job.CompletedAtUtc
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var hasMore = rows.Count > query.PageSize;
        var pageCount = hasMore ? query.PageSize : rows.Count;
        var items = new List<JobSummarySnapshot>(pageCount);

        for (var i = 0; i < pageCount; i++)
        {
            var row = rows[i];
            items.Add(new JobSummarySnapshot(
                row.JobId,
                row.TrustedOwner,
                row.Material,
                row.Profile,
                row.ExpandedPieceCount,
                row.Status,
                row.CommittedTerminationReason,
                row.FailureReason,
                row.InitialStartCommittedAtUtc.HasValue,
                row.AttemptCount,
                row.HasRetainedPlan,
                row.CreatedAtUtc,
                row.UpdatedAtUtc,
                row.CompletedAtUtc));
        }

        JobListCursor? nextCursor = null;
        if (hasMore && items.Count > 0)
        {
            var last = items[^1];
            nextCursor = new JobListCursor(last.CreatedAtUtc, last.JobId);
        }

        return new JobListPage(items, nextCursor, hasMore);
    }

    public async Task<CommittedJobResultReadOutcome> GetCommittedResultAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        var row = await _dbContext.Jobs
            .AsNoTracking()
            .Where(job => job.JobId == jobId)
            .Select(static job => new
            {
                job.JobId,
                job.Status,
                job.CommittedTerminationReason,
                job.FailureReason,
                job.HasRetainedPlan,
                job.CompletedAtUtc,
                HasResultRow = job.Result != null,
                ResultEffectiveLimitsJson = job.HasRetainedPlan
                    && (job.Status == JobStatus.Succeeded || job.Status == JobStatus.Cancelled || job.Status == JobStatus.TimedOut)
                    && job.Result != null
                    ? job.Result.EffectiveLimitsJson
                    : null,
                ResultPlanSnapshotJson = job.HasRetainedPlan
                    && (job.Status == JobStatus.Succeeded || job.Status == JobStatus.Cancelled || job.Status == JobStatus.TimedOut)
                    && job.Result != null
                    ? job.Result.PlanSnapshotJson
                    : null,
                Result = job.HasRetainedPlan
                    && (job.Status == JobStatus.Succeeded || job.Status == JobStatus.Cancelled || job.Status == JobStatus.TimedOut)
                    && job.Result != null
                    ? new CommittedResultRow
                    {
                        CommittedStatus = job.Result.CommittedStatus,
                        CommittedTerminationReason = job.Result.CommittedTerminationReason,
                        RawSolverTerminationReason = job.Result.RawSolverTerminationReason,
                        AlgorithmName = job.Result.AlgorithmName,
                        AlgorithmVersion = job.Result.AlgorithmVersion,
                        OptimalityProven = job.Result.OptimalityProven,
                        CommittedAtUtc = job.Result.CommittedAtUtc
                    }
                    : null
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return new CommittedJobResultReadOutcome(
                CommittedJobResultAvailability.NotFound,
                currentStatus: null,
                committedTerminationReason: null,
                failureReason: null,
                result: null);
        }

        if (!IsTerminalStatus(row.Status))
        {
            return new CommittedJobResultReadOutcome(
                CommittedJobResultAvailability.NotTerminal,
                currentStatus: row.Status,
                committedTerminationReason: null,
                failureReason: null,
                result: null);
        }

        if (!row.HasRetainedPlan)
        {
            return new CommittedJobResultReadOutcome(
                CommittedJobResultAvailability.TerminalWithoutPlan,
                currentStatus: row.Status,
                committedTerminationReason: row.CommittedTerminationReason,
                failureReason: row.FailureReason,
                result: null);
        }

        if (!CanRetainPlan(row.Status))
        {
            throw new InvalidOperationException(
                $"Persisted job '{row.JobId}' has status '{row.Status}' which cannot retain a committed cutting plan.");
        }

        if (!row.HasResultRow || row.Result is null)
        {
            throw new InvalidOperationException(
                $"Persisted job '{row.JobId}' indicates a retained plan but has no committed result row.");
        }

        if (!row.CommittedTerminationReason.HasValue || !row.CompletedAtUtc.HasValue)
        {
            throw new InvalidOperationException(
                $"Persisted terminal job '{row.JobId}' is missing required termination metadata or completion timestamp.");
        }

        var resultRow = row.Result;
        if (resultRow.CommittedStatus != row.Status)
        {
            throw new InvalidOperationException(
                $"Persisted result status '{resultRow.CommittedStatus}' disagrees with job status '{row.Status}' for job '{row.JobId}'.");
        }

        if (resultRow.CommittedTerminationReason != row.CommittedTerminationReason.Value)
        {
            throw new InvalidOperationException(
                $"Persisted result termination reason '{resultRow.CommittedTerminationReason}' disagrees with job termination reason '{row.CommittedTerminationReason.Value}' for job '{row.JobId}'.");
        }

        if (resultRow.CommittedAtUtc != row.CompletedAtUtc.Value)
        {
            throw new InvalidOperationException(
                $"Persisted result committed timestamp does not match job completion timestamp for job '{row.JobId}'.");
        }

        if (resultRow.OptimalityProven)
        {
            throw new InvalidOperationException(
                $"Persisted result for job '{row.JobId}' cannot claim optimalityProven = true.");
        }

        if (row.ResultEffectiveLimitsJson is null || row.ResultPlanSnapshotJson is null)
        {
            throw new InvalidOperationException(
                $"Persisted job '{row.JobId}' indicates a retained plan but is missing serialized result snapshots.");
        }

        var effectiveLimits = SnapshotJsonSerializer.DeserializeEffectiveLimits(row.ResultEffectiveLimitsJson);
        var plan = SnapshotJsonSerializer.DeserializePlan(row.ResultPlanSnapshotJson);

        if (!string.Equals(plan.AlgorithmName, resultRow.AlgorithmName, StringComparison.Ordinal)
            || !string.Equals(plan.AlgorithmVersion, resultRow.AlgorithmVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Persisted plan algorithm metadata disagrees with job_results metadata for job '{row.JobId}'.");
        }

        if (plan.SolverTerminationReason.HasValue && plan.SolverTerminationReason != resultRow.RawSolverTerminationReason)
        {
            throw new InvalidOperationException(
                $"Persisted plan solver termination reason disagrees with job_results metadata for job '{row.JobId}'.");
        }

        var committedResult = new CommittedJobResult(
            row.JobId,
            row.Status,
            resultRow.CommittedTerminationReason,
            resultRow.RawSolverTerminationReason,
            effectiveLimits,
            plan,
            resultRow.CommittedAtUtc);

        return new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.Available,
            currentStatus: row.Status,
            committedTerminationReason: resultRow.CommittedTerminationReason,
            failureReason: row.FailureReason,
            result: committedResult);
    }

    public async Task<JobUsageAudit?> GetUsageAuditAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var row = await _dbContext.Jobs
            .AsNoTracking()
            .Where(job => job.JobId == jobId)
            .Select(static job => new
            {
                job.JobId,
                job.TrustedOwner,
                job.ExpandedPieceCount,
                job.EffectiveLimitsJson,
                job.Status,
                job.CommittedTerminationReason,
                job.RawSolverTerminationReason,
                job.FailureReason,
                job.AlgorithmName,
                job.AlgorithmVersion,
                job.InitialStartCommittedAtUtc,
                job.CreatedAtUtc,
                job.CompletedAtUtc,
                Usage = job.UsageRecord == null
                    ? null
                    : new UsageRecordRow
                    {
                        TrustedOwner = job.UsageRecord.TrustedOwner,
                        ExpandedPieceCount = job.UsageRecord.ExpandedPieceCount,
                        EligibleRecordedAtUtc = job.UsageRecord.EligibleRecordedAtUtc,
                        EffectiveLimitsJson = job.UsageRecord.EffectiveLimitsJson,
                        Status = job.UsageRecord.Status,
                        CommittedTerminationReason = job.UsageRecord.CommittedTerminationReason,
                        RawSolverTerminationReason = job.UsageRecord.RawSolverTerminationReason,
                        FailureReason = job.UsageRecord.FailureReason,
                        AlgorithmName = job.UsageRecord.AlgorithmName,
                        AlgorithmVersion = job.UsageRecord.AlgorithmVersion,
                        CompletedAtUtc = job.UsageRecord.CompletedAtUtc
                    },
                Attempts = job.Attempts
                    .OrderBy(static attempt => attempt.AttemptNumber)
                    .Select(static attempt => new AttemptAuditRow
                    {
                        AttemptId = attempt.AttemptId,
                        AttemptNumber = attempt.AttemptNumber,
                        FenceToken = attempt.FenceToken,
                        Status = attempt.Status,
                        ClaimedAtUtc = attempt.ClaimedAtUtc,
                        StartedAtUtc = attempt.StartedAtUtc,
                        ClosedAtUtc = attempt.ClosedAtUtc,
                        ExecutionEvidence = attempt.ExecutionEvidence,
                        ExecutionDurationTicks = attempt.ExecutionDurationTicks,
                        RawSolverTerminationReason = attempt.RawSolverTerminationReason,
                        AlgorithmName = attempt.AlgorithmName,
                        AlgorithmVersion = attempt.AlgorithmVersion,
                        FailureDetail = attempt.FailureDetail
                    })
                    .ToList()
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var hasStartTimestamp = row.InitialStartCommittedAtUtc.HasValue;
        var hasUsageRecord = row.Usage is not null;
        if (hasStartTimestamp != hasUsageRecord)
        {
            throw new InvalidOperationException(
                $"Persisted eligibility boundary for job '{row.JobId}' is inconsistent: initial_start_committed_at_utc present={hasStartTimestamp}, usage record present={hasUsageRecord}.");
        }

        string trustedOwner;
        long expandedPieceCount;
        DateTime? initialStartCommittedAtUtc;
        string effectiveLimitsJson;
        JobStatus status;
        JobTerminationReason? committedTerminationReason;
        SolverTerminationReason? rawSolverTerminationReason;
        JobFailureReason? failureReason;
        string? algorithmName;
        string? algorithmVersion;
        DateTime? completedAtUtc;

        if (row.Usage is not null)
        {
            var usage = row.Usage;
            ValidateJobMatchesUsageRecord(
                row.JobId,
                row.TrustedOwner,
                row.ExpandedPieceCount,
                row.InitialStartCommittedAtUtc!.Value,
                row.Status,
                row.CommittedTerminationReason,
                row.RawSolverTerminationReason,
                row.FailureReason,
                row.CompletedAtUtc,
                usage);

            trustedOwner = usage.TrustedOwner;
            expandedPieceCount = usage.ExpandedPieceCount;
            initialStartCommittedAtUtc = usage.EligibleRecordedAtUtc;
            effectiveLimitsJson = usage.EffectiveLimitsJson;
            status = usage.Status;
            committedTerminationReason = usage.CommittedTerminationReason;
            rawSolverTerminationReason = usage.RawSolverTerminationReason;
            failureReason = usage.FailureReason;
            algorithmName = usage.AlgorithmName;
            algorithmVersion = usage.AlgorithmVersion;
            completedAtUtc = usage.CompletedAtUtc;
        }
        else
        {
            trustedOwner = row.TrustedOwner;
            expandedPieceCount = row.ExpandedPieceCount;
            initialStartCommittedAtUtc = null;
            effectiveLimitsJson = row.EffectiveLimitsJson;
            status = row.Status;
            committedTerminationReason = row.CommittedTerminationReason;
            rawSolverTerminationReason = row.RawSolverTerminationReason;
            failureReason = row.FailureReason;
            algorithmName = row.AlgorithmName;
            algorithmVersion = row.AlgorithmVersion;
            completedAtUtc = row.CompletedAtUtc;
        }

        var effectiveLimits = SnapshotJsonSerializer.DeserializeEffectiveLimits(effectiveLimitsJson);
        var attempts = new List<JobAttemptAudit>(row.Attempts.Count);
        foreach (var attempt in row.Attempts)
        {
            TimeSpan? executionDuration = attempt.ExecutionDurationTicks.HasValue
                ? TimeSpan.FromTicks(attempt.ExecutionDurationTicks.Value)
                : null;

            attempts.Add(new JobAttemptAudit(
                attempt.AttemptId,
                attempt.AttemptNumber,
                attempt.FenceToken,
                attempt.Status,
                attempt.ClaimedAtUtc,
                attempt.StartedAtUtc,
                attempt.ClosedAtUtc,
                attempt.ExecutionEvidence,
                executionDuration,
                attempt.RawSolverTerminationReason,
                attempt.AlgorithmName,
                attempt.AlgorithmVersion,
                attempt.FailureDetail));
        }

        return new JobUsageAudit(
            row.JobId,
            trustedOwner,
            hasUsageRecord,
            initialStartCommittedAtUtc,
            expandedPieceCount,
            effectiveLimits,
            status,
            committedTerminationReason,
            rawSolverTerminationReason,
            failureReason,
            algorithmName,
            algorithmVersion,
            row.CreatedAtUtc,
            completedAtUtc,
            attempts);
    }

    private static JobInterruption? BuildPendingInterruption(
        JobInterruptionKind? kind,
        DateTime? recordedAtUtc,
        Guid jobId)
    {
        if (kind.HasValue != recordedAtUtc.HasValue)
        {
            throw new InvalidOperationException(
                $"Persisted pending interruption metadata is incomplete for job '{jobId}'.");
        }

        if (!kind.HasValue)
        {
            return null;
        }

        return new JobInterruption(kind.Value, recordedAtUtc!.Value);
    }

    private static bool IsTerminalStatus(JobStatus status)
    {
        return status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut;
    }

    private static bool CanRetainPlan(JobStatus status)
    {
        return status is JobStatus.Succeeded or JobStatus.Cancelled or JobStatus.TimedOut;
    }

    private static void ValidateJobMatchesUsageRecord(
        Guid jobId,
        string jobOwner,
        long jobExpandedPieceCount,
        DateTime jobInitialStartCommittedAtUtc,
        JobStatus jobStatus,
        JobTerminationReason? jobCommittedTerminationReason,
        SolverTerminationReason? jobRawSolverTerminationReason,
        JobFailureReason? jobFailureReason,
        DateTime? jobCompletedAtUtc,
        UsageRecordRow usage)
    {
        if (!string.Equals(usage.TrustedOwner, jobOwner, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Persisted usage record owner disagrees with job owner for job '{jobId}'.");
        }

        if (usage.ExpandedPieceCount != jobExpandedPieceCount)
        {
            throw new InvalidOperationException(
                $"Persisted usage record expanded piece count disagrees with job row for job '{jobId}'.");
        }

        if (usage.EligibleRecordedAtUtc != jobInitialStartCommittedAtUtc)
        {
            throw new InvalidOperationException(
                $"Persisted usage record eligibility timestamp disagrees with job initial_start_committed_at_utc for job '{jobId}'.");
        }

        if (usage.Status != jobStatus
            || usage.CommittedTerminationReason != jobCommittedTerminationReason
            || usage.RawSolverTerminationReason != jobRawSolverTerminationReason
            || usage.FailureReason != jobFailureReason
            || usage.CompletedAtUtc != jobCompletedAtUtc)
        {
            throw new InvalidOperationException(
                $"Persisted usage record lifecycle outcome disagrees with job row for job '{jobId}'.");
        }
    }

    private sealed class CommittedResultRow
    {
        public JobStatus CommittedStatus { get; init; }

        public JobTerminationReason CommittedTerminationReason { get; init; }

        public SolverTerminationReason? RawSolverTerminationReason { get; init; }

        public string AlgorithmName { get; init; } = string.Empty;

        public string AlgorithmVersion { get; init; } = string.Empty;

        public bool OptimalityProven { get; init; }

        public DateTime CommittedAtUtc { get; init; }
    }

    private sealed class UsageRecordRow
    {
        public string TrustedOwner { get; init; } = string.Empty;

        public long ExpandedPieceCount { get; init; }

        public DateTime EligibleRecordedAtUtc { get; init; }

        public string EffectiveLimitsJson { get; init; } = string.Empty;

        public JobStatus Status { get; init; }

        public JobTerminationReason? CommittedTerminationReason { get; init; }

        public SolverTerminationReason? RawSolverTerminationReason { get; init; }

        public JobFailureReason? FailureReason { get; init; }

        public string? AlgorithmName { get; init; }

        public string? AlgorithmVersion { get; init; }

        public DateTime? CompletedAtUtc { get; init; }
    }

    private sealed class AttemptAuditRow
    {
        public Guid AttemptId { get; init; }

        public int AttemptNumber { get; init; }

        public long FenceToken { get; init; }

        public AttemptStatus Status { get; init; }

        public DateTime ClaimedAtUtc { get; init; }

        public DateTime? StartedAtUtc { get; init; }

        public DateTime? ClosedAtUtc { get; init; }

        public SolverExecutionEvidence ExecutionEvidence { get; init; }

        public long? ExecutionDurationTicks { get; init; }

        public SolverTerminationReason? RawSolverTerminationReason { get; init; }

        public string? AlgorithmName { get; init; }

        public string? AlgorithmVersion { get; init; }

        public string? FailureDetail { get; init; }
    }
}
