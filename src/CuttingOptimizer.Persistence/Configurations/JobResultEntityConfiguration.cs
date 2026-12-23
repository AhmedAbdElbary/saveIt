using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CuttingOptimizer.Persistence.Configurations;

internal sealed class JobResultEntityConfiguration : IEntityTypeConfiguration<JobResultEntity>
{
    public void Configure(EntityTypeBuilder<JobResultEntity> builder)
    {
        builder.ToTable("job_results", table =>
        {
            table.HasCheckConstraint(
                "ck_job_results_schema_version",
                "schema_version >= 1");
            table.HasCheckConstraint(
                "ck_job_results_committed_status",
                "committed_status IN ('Succeeded', 'Cancelled', 'TimedOut')");
            table.HasCheckConstraint(
                "ck_job_results_committed_termination_reason",
                "committed_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut')");
            table.HasCheckConstraint(
                "ck_job_results_raw_solver_termination_reason",
                "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
            table.HasCheckConstraint(
                "ck_job_results_optimality_proven_false",
                "optimality_proven = FALSE");
            table.HasCheckConstraint(
                "ck_job_results_algorithm_nonblank",
                "btrim(algorithm_name) <> '' AND btrim(algorithm_version) <> ''");
        });

        builder.HasKey(static result => result.JobId)
            .HasName("pk_job_results");

        builder.Property(static result => result.JobId)
            .HasColumnName("job_id")
            .ValueGeneratedNever();

        builder.Property(static result => result.SchemaVersion)
            .HasColumnName("schema_version")
            .IsRequired();

        builder.Property(static result => result.CommittedStatus)
            .HasColumnName("committed_status")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.EnumConverter<JobStatus>())
            .IsRequired();

        builder.Property(static result => result.CommittedTerminationReason)
            .HasColumnName("committed_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.EnumConverter<JobTerminationReason>())
            .IsRequired();

        builder.Property(static result => result.RawSolverTerminationReason)
            .HasColumnName("raw_solver_termination_reason")
            .HasMaxLength(32)
            .HasConversion(PersistenceValueConverters.NullableEnumConverter<SolverTerminationReason>());

        builder.Property(static result => result.AlgorithmName)
            .HasColumnName("algorithm_name")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NulSafeTextConverter)
            .IsRequired();

        builder.Property(static result => result.AlgorithmVersion)
            .HasColumnName("algorithm_version")
            .HasColumnType("text")
            .HasConversion(PersistenceValueConverters.NulSafeTextConverter)
            .IsRequired();

        builder.Property(static result => result.OptimalityProven)
            .HasColumnName("optimality_proven")
            .IsRequired();

        builder.Property(static result => result.EffectiveLimitsJson)
            .HasColumnName("effective_limits_json")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(static result => result.PlanSnapshotJson)
            .HasColumnName("plan_snapshot_json")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(static result => result.CommittedAtUtc)
            .HasColumnName("committed_at_utc")
            .HasColumnType("timestamp with time zone")
            .HasConversion(PersistenceValueConverters.UtcDateTimeConverter)
            .IsRequired();

        builder.HasOne(static result => result.Job)
            .WithOne(static job => job.Result)
            .HasForeignKey<JobResultEntity>(static result => result.JobId)
            .HasConstraintName("fk_job_results_job")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
