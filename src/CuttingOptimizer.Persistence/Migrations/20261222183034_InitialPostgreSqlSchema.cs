using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CuttingOptimizer.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialPostgreSqlSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "public");

            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "public",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    request_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    trusted_owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    material = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    profile = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    expanded_piece_count = table.Column<long>(type: "bigint", nullable: false),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    problem_snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                    effective_limits_json = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    pending_interruption_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    pending_interruption_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    committed_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    raw_solver_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    failure_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    algorithm_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    algorithm_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    initial_start_committed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    active_attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fence_token = table.Column<long>(type: "bigint", nullable: false),
                    lease_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    has_retained_plan = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.job_id);
                    table.CheckConstraint("ck_jobs_active_lease_pair", "(active_attempt_id IS NULL) = (lease_expires_at_utc IS NULL)");
                    table.CheckConstraint("ck_jobs_bounds", "expanded_piece_count > 0 AND schema_version >= 1 AND fence_token >= 0 AND attempt_count BETWEEN 0 AND 3");
                    table.CheckConstraint("ck_jobs_committed_termination_reason", "committed_termination_reason IS NULL OR committed_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
                    table.CheckConstraint("ck_jobs_failure_reason", "failure_reason IS NULL OR failure_reason IN ('SolverFailed', 'WorkBudgetExhaustedWithoutPlan', 'InvalidCandidatePlan', 'InfrastructureRetriesExhausted', 'ValidationBudgetExhausted')");
                    table.CheckConstraint("ck_jobs_nonblank_keys", "btrim(idempotency_key) <> '' AND btrim(trusted_owner) <> '' AND btrim(material) <> '' AND btrim(profile) <> ''");
                    table.CheckConstraint("ck_jobs_pending_interruption", "(pending_interruption_kind IS NULL) = (pending_interruption_at_utc IS NULL) AND (pending_interruption_kind IS NULL OR pending_interruption_kind IN ('Cancellation', 'Timeout'))");
                    table.CheckConstraint("ck_jobs_raw_solver_termination_reason", "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
                    table.CheckConstraint("ck_jobs_request_fingerprint_hex", "request_fingerprint ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_jobs_retained_plan_status", "NOT has_retained_plan OR status IN ('Succeeded', 'Cancelled', 'TimedOut')");
                    table.CheckConstraint("ck_jobs_running_requires_eligibility_and_attempt", "status <> 'Running' OR (active_attempt_id IS NOT NULL AND initial_start_committed_at_utc IS NOT NULL)");
                    table.CheckConstraint("ck_jobs_status", "status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'TimedOut')");
                    table.CheckConstraint("ck_jobs_terminal_state", "(status IN ('Succeeded', 'Failed', 'Cancelled', 'TimedOut') AND completed_at_utc IS NOT NULL AND committed_termination_reason IS NOT NULL AND active_attempt_id IS NULL AND lease_expires_at_utc IS NULL AND next_attempt_at_utc IS NULL) OR (status IN ('Queued', 'Running') AND completed_at_utc IS NULL AND committed_termination_reason IS NULL AND has_retained_plan = FALSE)");
                });

            migrationBuilder.CreateTable(
                name: "job_attempts",
                schema: "public",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_number = table.Column<int>(type: "integer", nullable: false),
                    fence_token = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    claimed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    execution_evidence = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    execution_duration_ticks = table.Column<long>(type: "bigint", nullable: true),
                    raw_solver_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    algorithm_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    algorithm_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    failure_detail = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_attempts", x => new { x.job_id, x.attempt_id });
                    table.CheckConstraint("ck_job_attempts_bounds", "attempt_number BETWEEN 1 AND 3 AND fence_token > 0");
                    table.CheckConstraint("ck_job_attempts_closed_status", "(closed_at_utc IS NULL AND status IN ('Claimed', 'Running')) OR (closed_at_utc IS NOT NULL AND status IN ('Succeeded', 'Failed', 'Cancelled', 'TimedOut', 'InfrastructureInterrupted'))");
                    table.CheckConstraint("ck_job_attempts_duration_nonnegative", "execution_duration_ticks IS NULL OR execution_duration_ticks >= 0");
                    table.CheckConstraint("ck_job_attempts_duration_only_executed", "execution_duration_ticks IS NULL OR execution_evidence = 'Executed'");
                    table.CheckConstraint("ck_job_attempts_evidence", "execution_evidence IN ('NotStarted', 'Unknown', 'Executed')");
                    table.CheckConstraint("ck_job_attempts_evidence_started", "(started_at_utc IS NULL AND execution_evidence = 'NotStarted') OR (started_at_utc IS NOT NULL AND execution_evidence IN ('Unknown', 'Executed'))");
                    table.CheckConstraint("ck_job_attempts_raw_reason_only_executed", "raw_solver_termination_reason IS NULL OR execution_evidence = 'Executed'");
                    table.CheckConstraint("ck_job_attempts_raw_solver_termination_reason", "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
                    table.CheckConstraint("ck_job_attempts_running_has_start", "status <> 'Running' OR started_at_utc IS NOT NULL");
                    table.CheckConstraint("ck_job_attempts_status", "status IN ('Claimed', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'TimedOut', 'InfrastructureInterrupted')");
                    table.ForeignKey(
                        name: "fk_job_attempts_job",
                        column: x => x.job_id,
                        principalSchema: "public",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_results",
                schema: "public",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    committed_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    committed_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    raw_solver_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    algorithm_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    algorithm_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    optimality_proven = table.Column<bool>(type: "boolean", nullable: false),
                    effective_limits_json = table.Column<string>(type: "jsonb", nullable: false),
                    plan_snapshot_json = table.Column<string>(type: "jsonb", nullable: false),
                    committed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_results", x => x.job_id);
                    table.CheckConstraint("ck_job_results_algorithm_nonblank", "btrim(algorithm_name) <> '' AND btrim(algorithm_version) <> ''");
                    table.CheckConstraint("ck_job_results_committed_status", "committed_status IN ('Succeeded', 'Cancelled', 'TimedOut')");
                    table.CheckConstraint("ck_job_results_committed_termination_reason", "committed_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut')");
                    table.CheckConstraint("ck_job_results_optimality_proven_false", "optimality_proven = FALSE");
                    table.CheckConstraint("ck_job_results_raw_solver_termination_reason", "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
                    table.CheckConstraint("ck_job_results_schema_version", "schema_version >= 1");
                    table.ForeignKey(
                        name: "fk_job_results_job",
                        column: x => x.job_id,
                        principalSchema: "public",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_usage_records",
                schema: "public",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    eligibility_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    trusted_owner = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    expanded_piece_count = table.Column<long>(type: "bigint", nullable: false),
                    eligible_recorded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    effective_limits_json = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    committed_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    raw_solver_termination_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    failure_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    algorithm_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    algorithm_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_usage_records", x => x.job_id);
                    table.CheckConstraint("ck_job_usage_records_bounds", "expanded_piece_count > 0 AND schema_version >= 1");
                    table.CheckConstraint("ck_job_usage_records_committed_termination_reason", "committed_termination_reason IS NULL OR committed_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
                    table.CheckConstraint("ck_job_usage_records_failure_reason", "failure_reason IS NULL OR failure_reason IN ('SolverFailed', 'WorkBudgetExhaustedWithoutPlan', 'InvalidCandidatePlan', 'InfrastructureRetriesExhausted', 'ValidationBudgetExhausted')");
                    table.CheckConstraint("ck_job_usage_records_owner_nonblank", "btrim(trusted_owner) <> ''");
                    table.CheckConstraint("ck_job_usage_records_raw_solver_termination_reason", "raw_solver_termination_reason IS NULL OR raw_solver_termination_reason IN ('Completed', 'WorkBudgetExhausted', 'Cancelled', 'TimedOut', 'Failed')");
                    table.CheckConstraint("ck_job_usage_records_status", "status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'TimedOut')");
                    table.CheckConstraint("ck_job_usage_records_terminal_state", "(status IN ('Succeeded', 'Failed', 'Cancelled', 'TimedOut') AND completed_at_utc IS NOT NULL AND committed_termination_reason IS NOT NULL) OR (status IN ('Queued', 'Running') AND completed_at_utc IS NULL AND committed_termination_reason IS NULL)");
                    table.ForeignKey(
                        name: "fk_job_usage_records_attempt",
                        columns: x => new { x.job_id, x.eligibility_attempt_id },
                        principalSchema: "public",
                        principalTable: "job_attempts",
                        principalColumns: new[] { "job_id", "attempt_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_usage_records_job",
                        column: x => x.job_id,
                        principalSchema: "public",
                        principalTable: "jobs",
                        principalColumn: "job_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_job_attempts_job_fence",
                schema: "public",
                table: "job_attempts",
                columns: new[] { "job_id", "fence_token" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_job_attempts_job_number",
                schema: "public",
                table: "job_attempts",
                columns: new[] { "job_id", "attempt_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_job_usage_records_job_id_eligibility_attempt_id",
                schema: "public",
                table: "job_usage_records",
                columns: new[] { "job_id", "eligibility_attempt_id" });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_claim_queue",
                schema: "public",
                table: "jobs",
                columns: new[] { "next_attempt_at_utc", "created_at_utc", "job_id" },
                filter: "status = 'Queued' AND active_attempt_id IS NULL AND pending_interruption_kind IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_list_keyset",
                schema: "public",
                table: "jobs",
                columns: new[] { "created_at_utc", "job_id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_recovery_expired_lease",
                schema: "public",
                table: "jobs",
                columns: new[] { "lease_expires_at_utc", "job_id" },
                filter: "active_attempt_id IS NOT NULL AND status IN ('Queued', 'Running')");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_recovery_pending_interruption",
                schema: "public",
                table: "jobs",
                columns: new[] { "updated_at_utc", "job_id" },
                filter: "pending_interruption_kind IS NOT NULL AND status IN ('Queued', 'Running')");

            migrationBuilder.CreateIndex(
                name: "ux_jobs_idempotency_key",
                schema: "public",
                table: "jobs",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.Sql(
                """
                ALTER TABLE public.jobs
                    ADD CONSTRAINT fk_jobs_active_attempt
                    FOREIGN KEY (job_id, active_attempt_id)
                    REFERENCES public.job_attempts (job_id, attempt_id)
                    ON DELETE RESTRICT
                    DEFERRABLE INITIALLY DEFERRED;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE public.jobs
                    DROP CONSTRAINT IF EXISTS fk_jobs_active_attempt;
                """);

            migrationBuilder.DropTable(
                name: "job_results",
                schema: "public");

            migrationBuilder.DropTable(
                name: "job_usage_records",
                schema: "public");

            migrationBuilder.DropTable(
                name: "job_attempts",
                schema: "public");

            migrationBuilder.DropTable(
                name: "jobs",
                schema: "public");
        }
    }
}
