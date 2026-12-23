using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Persistence.Entities;
using CuttingOptimizer.Persistence.Serialization;
using Microsoft.EntityFrameworkCore;

namespace CuttingOptimizer.IntegrationTests.Fixtures;

/// <summary>Bundle of persisted entities representing one coherent job lifecycle snapshot for integration tests.</summary>
public sealed class PersistedJobSeed
{
    public PersistedJobSeed(
        JobEntity job,
        IReadOnlyList<JobAttemptEntity> attempts,
        JobUsageRecordEntity? usageRecord,
        JobResultEntity? result)
    {
        Job = job;
        Attempts = attempts;
        UsageRecord = usageRecord;
        Result = result;
    }

    public JobEntity Job { get; }

    public IReadOnlyList<JobAttemptEntity> Attempts { get; }

    public JobUsageRecordEntity? UsageRecord { get; }

    public JobResultEntity? Result { get; }

    /// <summary>Persists all entities in one transaction without invoking any submission adapter.</summary>
    public async Task SaveAsync(CuttingOptimizerDbContext dbContext, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        dbContext.Jobs.Add(Job);
        if (Attempts.Count > 0)
        {
            dbContext.JobAttempts.AddRange(Attempts);
        }

        if (UsageRecord is not null)
        {
            dbContext.JobUsageRecords.Add(UsageRecord);
        }

        if (Result is not null)
        {
            dbContext.JobResults.Add(Result);
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Test-only builders for seeding PostgreSQL 18 job, attempt, usage, and result rows without calling P1-12 submission.</summary>
public static class PersistedJobSeedBuilder
{
    public const string DefaultOwner = "internal-owner";
    public const string DefaultAlgorithmName = "DeterministicSeed";
    public const string DefaultAlgorithmVersion = "1.0.0";

    public static CuttingOptimizerDbContext CreateDbContext(PostgresTestDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);

        var options = new DbContextOptionsBuilder<CuttingOptimizerDbContext>()
            .UseNpgsql(
                database.ConnectionString,
                static npgsql =>
                {
                    npgsql.SetPostgresVersion(18, 0);
                })
            .Options;

        return new CuttingOptimizerDbContext(options);
    }

    public static async Task ApplyMigrationsAsync(PostgresTestDatabase database, CancellationToken cancellationToken = default)
    {
        await using var dbContext = CreateDbContext(database);
        await dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    public static CuttingProblem CreateSampleProblem(
        LengthUnit? unit = null,
        string material = "Steel",
        string profile = "Box-40x40",
        KerfAccountingMode kerfMode = KerfAccountingMode.ActualCut,
        ActualCutBoundaryPolicy boundaryPolicy = ActualCutBoundaryPolicy.RequireFullKerf,
        OptimizationObjective objective = OptimizationObjective.BarsThenWaste,
        long stockInternalUnits = 160_000,
        long bladeWidthInternalUnits = 4_800,
        long startTrimInternalUnits = 0,
        long endTrimInternalUnits = 0,
        long minimumReusableInternalUnits = 16_000,
        IReadOnlyList<RequiredPiece>? pieces = null,
        DemandLimits? demandLimits = null)
    {
        var effectiveUnit = unit ?? LengthUnit.Millimeter;
        var settings = new CuttingSettings(
            effectiveUnit,
            LengthOperations.FromInternalUnits(stockInternalUnits, effectiveUnit, allowZero: false),
            LengthOperations.FromInternalUnits(bladeWidthInternalUnits, effectiveUnit, allowZero: true),
            kerfMode,
            LengthOperations.FromInternalUnits(minimumReusableInternalUnits, effectiveUnit, allowZero: true),
            LengthOperations.FromInternalUnits(startTrimInternalUnits, effectiveUnit, allowZero: true),
            LengthOperations.FromInternalUnits(endTrimInternalUnits, effectiveUnit, allowZero: true),
            boundaryPolicy,
            objective);

        var demand = pieces ??
        [
            new RequiredPiece("L1", LengthOperations.FromInternalUnits(64_000, effectiveUnit, allowZero: false), 2),
            new RequiredPiece("L2", LengthOperations.FromInternalUnits(48_000, effectiveUnit, allowZero: false), 1)
        ];

        var result = CuttingProblemFactory.Create(material, profile, settings, demand, demandLimits);
        if (!result.IsSuccess || result.Value is null)
        {
            var reason = string.Join("; ", result.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Sample problem creation failed: {reason}");
        }

        return result.Value;
    }

    public static EffectiveExecutionLimits CreateSampleLimits(
        long candidateEvaluations = 10_000,
        TimeSpan? executionTime = null)
    {
        var duration = executionTime ?? TimeSpan.FromSeconds(5);
        var ceilings = new ServerLimits(
            DemandLimits.Default,
            Math.Max(ServerLimits.DefaultMaximumCandidateEvaluations, candidateEvaluations),
            duration > ServerLimits.DefaultMaximumExecutionTime ? duration : ServerLimits.DefaultMaximumExecutionTime);

        var result = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(candidateEvaluations, duration), ceilings);
        if (!result.IsSuccess || result.Value is null)
        {
            var reason = string.Join("; ", result.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Sample execution limits creation failed: {reason}");
        }

        return result.Value;
    }

    public static CuttingPlan BuildValidatedSamplePlan(
        CuttingProblem problem,
        string algorithmName = DefaultAlgorithmName,
        string algorithmVersion = DefaultAlgorithmVersion,
        SolverTerminationReason? solverTerminationReason = SolverTerminationReason.Completed)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var bars = new List<CandidateBar>();
        foreach (var piece in problem.Pieces)
        {
            for (long instance = 0; instance < piece.Quantity; instance++)
            {
                bars.Add(new CandidateBar([new CandidatePlacement(piece.LineId!, instance, piece.Length)]));
            }
        }

        var candidate = new CuttingPlanCandidate(
            problem.Material,
            problem.Profile,
            problem.Settings,
            bars,
            algorithmName,
            algorithmVersion,
            solverTerminationReason,
            isComplete: true,
            optimalityProven: false);

        var result = CuttingPlanValidator.Validate(problem, candidate);
        if (!result.IsSuccess || result.Value is null)
        {
            var reason = string.Join("; ", result.Errors.Select(static error => $"{error.Field}: {error.Reason}"));
            throw new InvalidOperationException($"Sample cutting plan validation failed: {reason}");
        }

        return result.Value;
    }

    public static PersistedJobSeed CreateQueuedJob(
        DateTime createdAtUtc,
        Guid? jobId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        return FromJobState(state);
    }

    public static PersistedJobSeed CreateClaimedUnstartedJob(
        DateTime createdAtUtc,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        state = RequireSuccess(state.TryClaimAttempt(attemptId ?? Guid.NewGuid(), createdAtUtc.AddSeconds(1)));
        return FromJobState(state);
    }

    public static PersistedJobSeed CreateRetryPendingJob(
        DateTime createdAtUtc,
        bool priorAttemptStarted,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        var firstAttemptId = attemptId ?? Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(firstAttemptId, createdAtUtc.AddSeconds(1)));
        if (priorAttemptStarted)
        {
            state = RequireSuccess(state.TryCommitStart(
                firstAttemptId,
                state.FenceToken,
                DefaultAlgorithmName,
                DefaultAlgorithmVersion,
                createdAtUtc.AddSeconds(2)));
        }

        state = RequireSuccess(state.ReconcileInfrastructureInterruption(
            firstAttemptId,
            state.FenceToken,
            priorAttemptStarted ? SolverExecutionEvidence.Unknown : SolverExecutionEvidence.NotStarted,
            executionDuration: null,
            failureDetail: priorAttemptStarted ? "Simulated crash after start." : "Simulated crash before start.",
            utcNow: createdAtUtc.AddSeconds(3)));

        return FromJobState(state);
    }

    public static PersistedJobSeed CreateRunningJob(
        DateTime createdAtUtc,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        var activeAttemptId = attemptId ?? Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(activeAttemptId, createdAtUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(
            activeAttemptId,
            state.FenceToken,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            createdAtUtc.AddSeconds(2)));

        return FromJobState(state);
    }

    public static PersistedJobSeed CreateSucceededJob(
        DateTime createdAtUtc,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        TimeSpan? executionDuration = null,
        SolverTerminationReason rawSolverTerminationReason = SolverTerminationReason.Completed,
        string trustedOwner = DefaultOwner,
        string algorithmName = DefaultAlgorithmName,
        string algorithmVersion = DefaultAlgorithmVersion,
        string? failureDetail = null)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var plan = BuildValidatedSamplePlan(
            effectiveProblem,
            algorithmName: algorithmName,
            algorithmVersion: algorithmVersion,
            solverTerminationReason: rawSolverTerminationReason);

        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        var activeAttemptId = attemptId ?? Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(activeAttemptId, createdAtUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(
            activeAttemptId,
            state.FenceToken,
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            createdAtUtc.AddSeconds(2)));
        state = RequireSuccess(state.FinalizeTerminalOutcome(
            activeAttemptId,
            state.FenceToken,
            rawSolverTerminationReason,
            plan,
            executionDuration ?? TimeSpan.FromTicks(1_234_567),
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            explicitFailureReason: null,
            failureDetail: failureDetail,
            utcNow: createdAtUtc.AddSeconds(3)));

        return FromJobState(state);
    }

    public static PersistedJobSeed CreateFailedJob(
        DateTime createdAtUtc,
        JobFailureReason failureReason = JobFailureReason.SolverFailed,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        TimeSpan? executionDuration = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        var activeAttemptId = attemptId ?? Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(activeAttemptId, createdAtUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(
            activeAttemptId,
            state.FenceToken,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            createdAtUtc.AddSeconds(2)));
        state = RequireSuccess(state.FinalizeTerminalOutcome(
            activeAttemptId,
            state.FenceToken,
            rawSolverTerminationReason: null,
            validatedPlan: null,
            executionDuration: executionDuration,
            algorithmName: DefaultAlgorithmName,
            algorithmVersion: DefaultAlgorithmVersion,
            explicitFailureReason: failureReason,
            failureDetail: "Simulated deterministic failure.",
            utcNow: createdAtUtc.AddSeconds(3)));

        return FromJobState(state);
    }

    public static PersistedJobSeed CreateCancelledJob(
        DateTime createdAtUtc,
        bool started,
        bool retainPlan,
        SolverTerminationReason? rawSolverTerminationReason = null,
        TimeSpan? executionDuration = null,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        if (!started)
        {
            state = RequireSuccess(state.RecordInterruption(JobInterruptionKind.Cancellation, createdAtUtc.AddSeconds(1)));
            return FromJobState(state);
        }

        var activeAttemptId = attemptId ?? Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(activeAttemptId, createdAtUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(
            activeAttemptId,
            state.FenceToken,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            createdAtUtc.AddSeconds(2)));
        state = RequireSuccess(state.RecordInterruption(JobInterruptionKind.Cancellation, createdAtUtc.AddSeconds(3)));

        var plan = retainPlan
            ? BuildValidatedSamplePlan(effectiveProblem, solverTerminationReason: rawSolverTerminationReason ?? SolverTerminationReason.Completed)
            : null;
        var rawReason = plan is not null ? plan.SolverTerminationReason : rawSolverTerminationReason;

        state = RequireSuccess(state.FinalizeTerminalOutcome(
            activeAttemptId,
            state.FenceToken,
            rawReason,
            plan,
            executionDuration,
            plan?.AlgorithmName ?? DefaultAlgorithmName,
            plan?.AlgorithmVersion ?? DefaultAlgorithmVersion,
            explicitFailureReason: null,
            failureDetail: "Cancelled during execution.",
            utcNow: createdAtUtc.AddSeconds(4)));

        return FromJobState(state);
    }

    public static PersistedJobSeed CreateTimedOutJob(
        DateTime createdAtUtc,
        bool retainPlan,
        SolverTerminationReason? rawSolverTerminationReason = null,
        TimeSpan? executionDuration = null,
        Guid? jobId = null,
        Guid? attemptId = null,
        string? idempotencyKey = null,
        CuttingProblem? problem = null,
        EffectiveExecutionLimits? limits = null,
        string trustedOwner = DefaultOwner)
    {
        var effectiveProblem = problem ?? CreateSampleProblem();
        var effectiveLimits = limits ?? CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            jobId ?? Guid.NewGuid(),
            idempotencyKey ?? $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(effectiveProblem).Value,
            trustedOwner,
            effectiveProblem,
            effectiveLimits,
            createdAtUtc);

        var activeAttemptId = attemptId ?? Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(activeAttemptId, createdAtUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(
            activeAttemptId,
            state.FenceToken,
            DefaultAlgorithmName,
            DefaultAlgorithmVersion,
            createdAtUtc.AddSeconds(2)));
        state = RequireSuccess(state.RecordInterruption(JobInterruptionKind.Timeout, createdAtUtc.AddSeconds(3)));

        var plan = retainPlan
            ? BuildValidatedSamplePlan(effectiveProblem, solverTerminationReason: rawSolverTerminationReason ?? SolverTerminationReason.TimedOut)
            : null;
        var rawReason = plan is not null ? plan.SolverTerminationReason : rawSolverTerminationReason;

        state = RequireSuccess(state.FinalizeTerminalOutcome(
            activeAttemptId,
            state.FenceToken,
            rawReason,
            plan,
            executionDuration,
            plan?.AlgorithmName ?? DefaultAlgorithmName,
            plan?.AlgorithmVersion ?? DefaultAlgorithmVersion,
            explicitFailureReason: null,
            failureDetail: "Timed out during execution.",
            utcNow: createdAtUtc.AddSeconds(4)));

        return FromJobState(state);
    }

    public static PersistedJobSeed FromJobState(OptimizationJobState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var problemJson = SnapshotJsonSerializer.SerializeProblem(state.Problem);
        var limitsJson = SnapshotJsonSerializer.SerializeEffectiveLimits(state.EffectiveLimits);

        var job = new JobEntity
        {
            JobId = state.JobId,
            IdempotencyKey = state.IdempotencyKey,
            RequestFingerprint = state.RequestFingerprint,
            TrustedOwner = state.TrustedOwner,
            Material = state.Problem.Material,
            Profile = state.Problem.Profile,
            ExpandedPieceCount = state.ExpandedPieceCount,
            SchemaVersion = SnapshotJsonSerializer.CurrentSchemaVersion,
            ProblemSnapshotJson = problemJson,
            EffectiveLimitsJson = limitsJson,
            Status = state.Status,
            PendingInterruptionKind = state.PendingInterruption?.Kind,
            PendingInterruptionAtUtc = state.PendingInterruption?.RecordedAtUtc,
            CommittedTerminationReason = state.CommittedTerminationReason,
            RawSolverTerminationReason = state.RawSolverTerminationReason,
            FailureReason = state.FailureReason,
            AlgorithmName = state.AlgorithmName,
            AlgorithmVersion = state.AlgorithmVersion,
            InitialStartCommittedAtUtc = state.InitialStartCommittedAtUtc,
            ActiveAttemptId = state.ActiveAttemptId,
            FenceToken = state.FenceToken,
            LeaseExpiresAtUtc = state.LeaseExpiresAtUtc,
            NextAttemptAtUtc = state.NextAttemptAtUtc,
            AttemptCount = state.AttemptCount,
            HasRetainedPlan = state.RetainedPlan is not null,
            CreatedAtUtc = state.CreatedAtUtc,
            UpdatedAtUtc = state.UpdatedAtUtc,
            CompletedAtUtc = state.CompletedAtUtc
        };

        var attempts = state.Attempts.Select(attempt => new JobAttemptEntity
        {
            JobId = state.JobId,
            AttemptId = attempt.AttemptId,
            AttemptNumber = attempt.AttemptNumber,
            FenceToken = attempt.FenceToken,
            Status = attempt.Status,
            ClaimedAtUtc = attempt.ClaimedAtUtc,
            StartedAtUtc = attempt.StartedAtUtc,
            ClosedAtUtc = attempt.ClosedAtUtc,
            ExecutionEvidence = attempt.ExecutionEvidence,
            ExecutionDurationTicks = attempt.ExecutionDuration?.Ticks,
            RawSolverTerminationReason = attempt.RawSolverTerminationReason,
            AlgorithmName = attempt.AlgorithmName,
            AlgorithmVersion = attempt.AlgorithmVersion,
            FailureDetail = attempt.FailureDetail
        }).ToList();

        JobUsageRecordEntity? usageRecord = null;
        if (state.InitialStartCommittedAtUtc.HasValue)
        {
            var eligibilityAttempt = state.Attempts.First(static attempt => attempt.StartedAtUtc.HasValue);
            usageRecord = new JobUsageRecordEntity
            {
                JobId = state.JobId,
                EligibilityAttemptId = eligibilityAttempt.AttemptId,
                TrustedOwner = state.TrustedOwner,
                ExpandedPieceCount = state.ExpandedPieceCount,
                EligibleRecordedAtUtc = state.InitialStartCommittedAtUtc.Value,
                SchemaVersion = SnapshotJsonSerializer.CurrentSchemaVersion,
                EffectiveLimitsJson = limitsJson,
                Status = state.Status,
                CommittedTerminationReason = state.CommittedTerminationReason,
                RawSolverTerminationReason = state.RawSolverTerminationReason,
                FailureReason = state.FailureReason,
                AlgorithmName = state.AlgorithmName,
                AlgorithmVersion = state.AlgorithmVersion,
                CompletedAtUtc = state.CompletedAtUtc,
                UpdatedAtUtc = state.UpdatedAtUtc
            };
        }

        JobResultEntity? result = null;
        if (state.RetainedPlan is not null && state.CommittedTerminationReason.HasValue && state.CompletedAtUtc.HasValue)
        {
            result = new JobResultEntity
            {
                JobId = state.JobId,
                SchemaVersion = SnapshotJsonSerializer.CurrentSchemaVersion,
                CommittedStatus = state.Status,
                CommittedTerminationReason = state.CommittedTerminationReason.Value,
                RawSolverTerminationReason = state.RawSolverTerminationReason,
                AlgorithmName = state.RetainedPlan.AlgorithmName,
                AlgorithmVersion = state.RetainedPlan.AlgorithmVersion,
                OptimalityProven = state.RetainedPlan.OptimalityProven,
                EffectiveLimitsJson = limitsJson,
                PlanSnapshotJson = SnapshotJsonSerializer.SerializePlan(state.RetainedPlan),
                CommittedAtUtc = state.CompletedAtUtc.Value
            };
        }

        return new PersistedJobSeed(job, attempts, usageRecord, result);
    }

    private static OptimizationJobState RequireSuccess(TransitionResult<OptimizationJobState> result)
    {
        if (!result.IsSuccess || result.Value is null)
        {
            throw new InvalidOperationException($"Seed state transition failed ({result.FailureReason}): {result.Message}");
        }

        return result.Value;
    }
}
