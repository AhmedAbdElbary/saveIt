using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CuttingOptimizer.Persistence.Configurations;

internal sealed class JobEntityConfiguration : IEntityTypeConfiguration<JobEntity>
{
    public void Configure(EntityTypeBuilder<JobEntity> builder)
    {
        builder.ToTable("jobs", table =>
        {
            table.HasCheckConstraint(
                "ck_jobs_status",
                "status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'TimedOut')");
            table.HasCheckConstraint(
                "ck_jobs_pending_interruption",
                "(pending_interruption_kind IS NULL) = (pending_interruption_at_utc IS NULL) " +
                "AND (pending_interruption_kind IS NULL OR pending_interruption_kind IN ('Cancellation', 'Timeout'))");
            table.HasCheckConstraint(
                "ck_jobs_committed_termination_reason",
                "committed_termination_reason IS NULL OR committed_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
            table.HasCheckConstraint(
                "ck_jobs_raw_solver_termination_reason",
                "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
            table.HasCheckConstraint(
                "ck_jobs_failure_reason",
                "failure_reason IS NULL OR failure_reason IN ('SolverFailed', 'WorkBudgetExhaustedWithoutPlan', 'InvalidCandidatePlan', 'InfrastructureRetriesExhausted', 'ValidationBudgetExhausted')");
            table.HasCheckConstraint(
                "ck_jobs_active_lease_pair",
                "(active_attempt_id IS NULL) = (lease_expires_at_utc IS NULL)");
            table.HasCheckConstraint(
                "ck_jobs_terminal_state",
                "(status IN ('Succeeded', 'Failed', 'Cancelled', 'TimedOut') " +
                "AND completed_at_utc IS NOT NULL " +
                "AND committed_termination_reason IS NOT NULL " +
                "AND active_attempt_id IS NULL " +
                "AND lease_expires_at_utc IS NULL " +
                "AND next_attempt_at_utc IS NULL) " +
                "OR (status IN ('Queued', 'Running') " +
                "AND completed_at_utc IS NULL " +
                "AND committed_termination_reason IS NULL " +
                "AND has_retained_plan = FALSE)");
            table.HasCheckConstraint(
                "ck_jobs_running_requires_eligibility_and_attempt",
                "status <> 'Running' OR (active_attempt_id IS NOT NULL AND initial_start_committed_at_utc IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_jobs_retained_plan_status",
                "NOT has_retained_plan OR status IN ('Succeeded', 'Cancelled', 'TimedOut')");
            table.HasCheckConstraint(
                "ck_jobs_bounds",
                $"expanded_piece_count > 0 AND schema_version >= 1 AND fence_token >= 0 AND attempt_count BETWEEN 0 AND {JobExecutionPolicy.MaxAttempts}");
            table.HasCheckConstraint(
                "ck_jobs_nonblank_keys",
                "btrim(idempotency_key) <> '' AND btrim(trusted_owner) <> '' AND btrim(material) <> '' AND btrim(profile) <> ''");
            table.HasCheckConstraint(
                "ck_jobs_request_fingerprint_hex",
                "request_fingerprint ~ '^[0-9a-f]{64}$'");
        });

        builder.HasKey(static job => job.JobId)
            .HasName("pk_jobs");

        builder.Property(static job => job.JobId)
            .HasColumnName("job_id")
            .ValueGeneratedNever();

        builder.Property(static job => job.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(IdempotencyKeyRules.MaxLength)
            .IsRequired();

        builder.Property(static job => job.RequestFingerprint)
            .HasColumnName("request_fingerprint")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(static job => job.TrustedOwner)
            .HasColumnName("trusted_owner")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NulSafeTextConverter)
            .IsRequired();

        builder.Property(static job => job.Material)
            .HasColumnName("material")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NulSafeTextConverter)
            .IsRequired();

        builder.Property(static job => job.Profile)
            .HasColumnName("profile")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NulSafeTextConverter)
            .IsRequired();

        builder.Property(static job => job.ExpandedPieceCount)
            .HasColumnName("expanded_piece_count")
            .IsRequired();

        builder.Property(static job => job.SchemaVersion)
            .HasColumnName("schema_version")
            .IsRequired();

        builder.Property(static job => job.ProblemSnapshotJson)
            .HasColumnName("problem_snapshot_json")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(static job => job.EffectiveLimitsJson)
            .HasColumnName("effective_limits_json")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(static job => job.Status)
            .HasColumnName("status")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.EnumConverter<JobStatus>())
            .IsRequired();

        builder.Property(static job => job.PendingInterruptionKind)
            .HasColumnName("pending_interruption_kind")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<JobInterruptionKind>());

        builder.Property(static job => job.PendingInterruptionAtUtc)
            .HasColumnName("pending_interruption_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static job => job.CommittedTerminationReason)
            .HasColumnName("committed_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<JobTerminationReason>());

        builder.Property(static job => job.RawSolverTerminationReason)
            .HasColumnName("raw_solver_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<SolverTerminationReason>());

        builder.Property(static job => job.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(64)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<JobFailureReason>());

        builder.Property(static job => job.AlgorithmName)
            .HasColumnName("algorithm_name")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.Property(static job => job.AlgorithmVersion)
            .HasColumnName("algorithm_version")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.Property(static job => job.InitialStartCommittedAtUtc)
            .HasColumnName("initial_start_committed_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static job => job.ActiveAttemptId)
            .HasColumnName("active_attempt_id");

        builder.Property(static job => job.FenceToken)
            .HasColumnName("fence_token")
            .IsRequired();

        builder.Property(static job => job.LeaseExpiresAtUtc)
            .HasColumnName("lease_expires_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static job => job.NextAttemptAtUtc)
            .HasColumnName("next_attempt_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static job => job.AttemptCount)
            .HasColumnName("attempt_count")
            .IsRequired();

        builder.Property(static job => job.HasRetainedPlan)
            .HasColumnName("has_retained_plan")
            .IsRequired();

        builder.Property(static job => job.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.UtcDateTimeConverter)
            .IsRequired();

        builder.Property(static job => job.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.UtcDateTimeConverter)
            .IsRequired();

        builder.Property(static job => job.CompletedAtUtc)
            .HasColumnName("completed_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static job => job.Version)
            .IsRowVersion();

        builder.HasIndex(static job => job.IdempotencyKey)
            .IsUnique()
            .HasDatabaseName("ux_jobs_idempotency_key");

        builder.HasIndex(static job => new { job.NextAttemptAtUtc, job.CreatedAtUtc, job.JobId })
            .HasDatabaseName("ix_jobs_claim_queue")
            .HasFilter("status = 'Queued' AND active_attempt_id IS NULL AND pending_interruption_kind IS NULL");

        builder.HasIndex(static job => new { job.UpdatedAtUtc, job.JobId })
            .HasDatabaseName("ix_jobs_recovery_pending_interruption")
            .HasFilter("pending_interruption_kind IS NOT NULL AND status IN ('Queued', 'Running')");

        builder.HasIndex(static job => new { job.LeaseExpiresAtUtc, job.JobId })
            .HasDatabaseName("ix_jobs_recovery_expired_lease")
            .HasFilter("active_attempt_id IS NOT NULL AND status IN ('Queued', 'Running')");

        builder.HasIndex(static job => new { job.CreatedAtUtc, job.JobId })
            .IsDescending(true, true)
            .HasDatabaseName("ix_jobs_list_keyset");
    }
}
