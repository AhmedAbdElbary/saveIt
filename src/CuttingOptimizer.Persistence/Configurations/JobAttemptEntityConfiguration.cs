using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CuttingOptimizer.Persistence.Configurations;

internal sealed class JobAttemptEntityConfiguration : IEntityTypeConfiguration<JobAttemptEntity>
{
    public void Configure(EntityTypeBuilder<JobAttemptEntity> builder)
    {
        builder.ToTable("job_attempts", table =>
        {
            table.HasCheckConstraint(
                "ck_job_attempts_bounds",
                $"attempt_number BETWEEN 1 AND {JobExecutionPolicy.MaxAttempts} AND fence_token > 0");
            table.HasCheckConstraint(
                "ck_job_attempts_status",
                "status IN ('Claimed', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'TimedOut', 'InfrastructureInterrupted')");
            table.HasCheckConstraint(
                "ck_job_attempts_evidence",
                "execution_evidence IN ('NotStarted', 'Unknown', 'Executed')");
            table.HasCheckConstraint(
                "ck_job_attempts_raw_solver_termination_reason",
                "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
            table.HasCheckConstraint(
                "ck_job_attempts_duration_nonnegative",
                "execution_duration_ticks IS NULL OR execution_duration_ticks >= 0");
            table.HasCheckConstraint(
                "ck_job_attempts_evidence_started",
                "(started_at_utc IS NULL AND execution_evidence = 'NotStarted') " +
                "OR (started_at_utc IS NOT NULL AND execution_evidence IN ('Unknown', 'Executed'))");
            table.HasCheckConstraint(
                "ck_job_attempts_duration_only_executed",
                "execution_duration_ticks IS NULL OR execution_evidence = 'Executed'");
            table.HasCheckConstraint(
                "ck_job_attempts_raw_reason_only_executed",
                "raw_solver_termination_reason IS NULL OR execution_evidence = 'Executed'");
            table.HasCheckConstraint(
                "ck_job_attempts_closed_status",
                "(closed_at_utc IS NULL AND status IN ('Claimed', 'Running')) " +
                "OR (closed_at_utc IS NOT NULL AND status IN ('Succeeded', 'Failed', 'Cancelled', 'TimedOut', 'InfrastructureInterrupted'))");
            table.HasCheckConstraint(
                "ck_job_attempts_running_has_start",
                "status <> 'Running' OR started_at_utc IS NOT NULL");
        });

        builder.HasKey(static attempt => new { attempt.JobId, attempt.AttemptId })
            .HasName("pk_job_attempts");

        builder.Property(static attempt => attempt.JobId)
            .HasColumnName("job_id")
            .ValueGeneratedNever();

        builder.Property(static attempt => attempt.AttemptId)
            .HasColumnName("attempt_id")
            .ValueGeneratedNever();

        builder.Property(static attempt => attempt.AttemptNumber)
            .HasColumnName("attempt_number")
            .IsRequired();

        builder.Property(static attempt => attempt.FenceToken)
            .HasColumnName("fence_token")
            .IsRequired();

        builder.Property(static attempt => attempt.Status)
            .HasColumnName("status")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.EnumConverter<AttemptStatus>())
            .IsRequired();

        builder.Property(static attempt => attempt.ClaimedAtUtc)
            .HasColumnName("claimed_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.UtcDateTimeConverter)
            .IsRequired();

        builder.Property(static attempt => attempt.StartedAtUtc)
            .HasColumnName("started_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static attempt => attempt.ClosedAtUtc)
            .HasColumnName("closed_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.NullableUtcDateTimeConverter);

        builder.Property(static attempt => attempt.ExecutionEvidence)
            .HasColumnName("execution_evidence")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.EnumConverter<SolverExecutionEvidence>())
            .IsRequired();

        builder.Property(static attempt => attempt.ExecutionDurationTicks)
            .HasColumnName("execution_duration_ticks");

        builder.Property(static attempt => attempt.RawSolverTerminationReason)
            .HasColumnName("raw_solver_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<SolverTerminationReason>());

        builder.Property(static attempt => attempt.AlgorithmName)
            .HasColumnName("algorithm_name")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.Property(static attempt => attempt.AlgorithmVersion)
            .HasColumnName("algorithm_version")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.Property(static attempt => attempt.FailureDetail)
            .HasColumnName("failure_detail")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NullableNulSafeTextConverter);

        builder.HasOne(static attempt => attempt.Job)
            .WithMany(static job => job.Attempts)
            .HasForeignKey(static attempt => attempt.JobId)
            .HasConstraintName("fk_job_attempts_job")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(static attempt => new { attempt.JobId, attempt.AttemptNumber })
            .IsUnique()
            .HasDatabaseName("ux_job_attempts_job_number");

        builder.HasIndex(static attempt => new { attempt.JobId, attempt.FenceToken })
            .IsUnique()
            .HasDatabaseName("ux_job_attempts_job_fence");
    }
}
