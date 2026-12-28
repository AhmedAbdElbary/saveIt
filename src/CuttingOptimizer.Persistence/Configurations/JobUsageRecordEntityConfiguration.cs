using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CuttingOptimizer.Persistence.Configurations;

internal sealed class JobUsageRecordEntityConfiguration : IEntityTypeConfiguration<JobUsageRecordEntity>
{
    public void Configure(EntityTypeBuilder<JobUsageRecordEntity> builder)
    {
        builder.ToTable("job_usage_records", table =>
        {
            table.HasCheckConstraint(
                "ck_job_usage_records_status",
                "status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'TimedOut')");
            table.HasCheckConstraint(
                "ck_job_usage_records_committed_termination_reason",
                "committed_termination_reason IS NULL OR committed_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
            table.HasCheckConstraint(
                "ck_job_usage_records_raw_solver_termination_reason",
                "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
            table.HasCheckConstraint(
                "ck_job_usage_records_failure_reason",
                "failure_reason IS NULL OR failure_reason IN ('SolverFailed', 'WorkBudgetExhaustedWithoutPlan', 'InvalidCandidatePlan', 'InfrastructureRetriesExhausted', 'ValidationBudgetExhausted')");
            table.HasCheckConstraint(
                "ck_job_usage_records_terminal_state",
                "(status IN ('Succeeded', 'Failed', 'Cancelled', 'TimedOut') " +
                "AND completed_at_utc IS NOT NULL " +
                "AND committed_termination_reason IS NOT NULL) " +
                "OR (status IN ('Queued', 'Running') " +
                "AND completed_at_utc IS NULL " +
                "AND committed_termination_reason IS NULL)");
            table.HasCheckConstraint(
                "ck_job_usage_records_bounds",
                "expanded_piece_count > 0 AND schema_version >= 1");
            table.HasCheckConstraint(
                "ck_job_usage_records_owner_nonblank",
                "btrim(trusted_owner) <> ''");
        });

        builder.HasKey(static usage => usage.JobId)
            .HasName("pk_job_usage_records");

        builder.Property(static usage => usage.JobId)
            .HasColumnName("job_id")
            .ValueGeneratedNever();

        builder.Property(static usage => usage.EligibilityAttemptId)
            .HasColumnName("eligibility_attempt_id")
            .IsRequired();

        builder.Property(static usage => usage.TrustedOwner)
            .HasColumnName("trusted_owner")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NulSafeTextConverter)
            .IsRequired();

        builder.Property(static usage => usage.ExpandedPieceCount)
            .HasColumnName("expanded_piece_count")
            .IsRequired();

        builder.Property(static usage => usage.EligibleRecordedAtUtc)
            .HasColumnName("eligible_recorded_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.UtcDateTimeConverter)
            .IsRequired();

        builder.Property(static usage => usage.SchemaVersion)
            .HasColumnName("schema_version")
            .IsRequired();

        builder.Property(static usage => usage.EffectiveLimitsJson)
            .HasColumnName("effective_limits_json")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(static usage => usage.Status)
            .HasColumnName("status")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.EnumConverter<JobStatus>())
            .IsRequired();

        builder.Property(static usage => usage.CommittedTerminationReason)
            .HasColumnName("committed_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<JobTerminationReason>());

        builder.Property(static usage => usage.RawSolverTerminationReason)
            .HasColumnName("raw_solver_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<SolverTerminationReason>());

        builder.Property(static usage => usage.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(64)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<JobFailureReason>());

        builder.Property(static usage => usage.AlgorithmName)
            .HasColumnName("algorithm_name")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.Property(static usage => usage.AlgorithmVersion)
            .HasColumnName("algorithm_version")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.Property(static usage => usage.CompletedAtUtc)
            .HasColumnName("completed_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static usage => usage.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.UtcDateTimeConverter)
            .IsRequired();

        builder.Property(static usage => usage.Version)
            .IsRowVersion();

        builder.HasOne(static usage => usage.Job)
            .WithOne(static job => job.UsageRecord)
            .HasForeignKey<JobUsageRecordEntity>(static usage => usage.JobId)
            .HasConstraintName("fk_job_usage_records_job")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(static usage => usage.EligibilityAttempt)
            .WithMany()
            .HasForeignKey(static usage => new { usage.JobId, usage.EligibilityAttemptId })
            .HasPrincipalKey(static attempt => new { attempt.JobId, attempt.AttemptId })
            .HasConstraintName("fk_job_usage_records_attempt")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
