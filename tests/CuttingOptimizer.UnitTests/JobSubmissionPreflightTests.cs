using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public sealed class JobSubmissionPreflightTests
{
    private static readonly DateTime SubmittedAtUtc = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
    private static readonly ServerLimits DefaultLimits = ServerLimits.Default;

    [Fact]
    public async Task Actual_cut_full_kerf_99_on_100_with_3_kerf_rejects_without_calling_port()
    {
        var port = new RecordingSubmissionPort();
        var service = new JobSubmissionService(port, DefaultLimits);
        var request = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "99", 1)]);

        var result = await service.SubmitAsync(request);

        Assert.Equal(JobSubmissionOutcome.ValidationFailed, result.Outcome);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Snapshot);
        Assert.Equal(0, port.CallCount);
        var error = Assert.Single(result.Errors);
        Assert.Equal("demand[0].length", error.Field);
        Assert.Contains("kerf", error.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Conservative_100_on_100_with_3_kerf_rejects_without_calling_port()
    {
        var port = new RecordingSubmissionPort();
        var service = new JobSubmissionService(port, DefaultLimits);
        var request = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ConservativePerPiece,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "100", 1)]);

        var result = await service.SubmitAsync(request);

        Assert.Equal(JobSubmissionOutcome.ValidationFailed, result.Outcome);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Snapshot);
        Assert.Equal(0, port.CallCount);
        var error = Assert.Single(result.Errors);
        Assert.Equal("demand[0].length", error.Field);
        Assert.Contains("kerf", error.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("99", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd)]
    [InlineData("100", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf)]
    [InlineData("97", KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf)]
    public async Task Feasible_fresh_bar_boundaries_pass_preflight_and_invoke_port(
        string pieceMm,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary)
    {
        var port = new RecordingSubmissionPort();
        var service = new JobSubmissionService(port, DefaultLimits);
        var request = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: mode,
            boundary: boundary,
            pieces: [CreatePiece("L1", pieceMm, 2)]);

        var result = await service.SubmitAsync(request);

        Assert.Equal(JobSubmissionOutcome.Accepted, result.Outcome);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(1, port.CallCount);
        Assert.Equal(request.JobId, port.LastCommand!.JobId);
        Assert.Equal(request.TrustedOwner, port.LastCommand.TrustedOwner);
        Assert.Equal(request.IdempotencyKey, port.LastCommand.IdempotencyKey);
    }

    [Fact]
    public async Task Piece_exceeding_usable_length_after_trims_and_zero_usable_stock_reject()
    {
        var port = new RecordingSubmissionPort();
        var service = new JobSubmissionService(port, DefaultLimits);

        var trimRequest = CreateRequest(
            stockMm: "100",
            bladeMm: "0",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces:
            [
                CreatePiece("OK", "90", 1),
                CreatePiece("TOO-LONG", "91", 1)
            ],
            startTrimMm: "5",
            endTrimMm: "5");

        var trimResult = await service.SubmitAsync(trimRequest);
        Assert.Equal(JobSubmissionOutcome.ValidationFailed, trimResult.Outcome);
        Assert.Equal(0, port.CallCount);
        var trimError = Assert.Single(trimResult.Errors);
        Assert.Equal("demand[1].length", trimError.Field);
        Assert.Contains("usable length", trimError.Reason, StringComparison.OrdinalIgnoreCase);

        var zeroUsableRequest = CreateRequest(
            stockMm: "100",
            bladeMm: "0",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("P1", "1", 1)],
            startTrimMm: "50",
            endTrimMm: "50");

        var zeroUsableResult = await service.SubmitAsync(zeroUsableRequest);
        Assert.Equal(JobSubmissionOutcome.ValidationFailed, zeroUsableResult.Outcome);
        Assert.Equal(0, port.CallCount);
        Assert.Single(zeroUsableResult.Errors);
        Assert.Equal("demand[0].length", zeroUsableResult.Errors[0].Field);
    }

    [Fact]
    public async Task Structural_key_schema_policy_and_ceiling_errors_reject_without_calling_port()
    {
        var port = new RecordingSubmissionPort();
        var strictLimits = new ServerLimits(
            new DemandLimits(maximumDemandRows: 1, maximumExpandedPieces: 2),
            maximumCandidateEvaluations: 500,
            maximumExecutionTime: TimeSpan.FromSeconds(2));
        var service = new JobSubmissionService(port, strictLimits);

        var badKey = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "50", 1)],
            idempotencyKey: "has space");
        var badKeyResult = await service.SubmitAsync(badKey);
        Assert.Equal(JobSubmissionOutcome.ValidationFailed, badKeyResult.Outcome);
        Assert.Contains(badKeyResult.Errors, static e => e.Field == "Idempotency-Key");

        var badSchema = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "50", 1)],
            schemaVersion: 2);
        var badSchemaResult = await service.SubmitAsync(badSchema);
        Assert.Equal(JobSubmissionOutcome.ValidationFailed, badSchemaResult.Outcome);
        Assert.Contains(badSchemaResult.Errors, static e => e.Field == "schemaVersion");

        var badPolicy = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ConservativePerPiece,
            boundary: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            pieces: [CreatePiece("L1", "50", 1)]);
        var badPolicyResult = await service.SubmitAsync(badPolicy);
        Assert.Equal(JobSubmissionOutcome.ValidationFailed, badPolicyResult.Outcome);
        Assert.NotEmpty(badPolicyResult.Errors);

        var overCaps = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "50", 3)],
            requestedLimits: new RequestedExecutionLimits(600, TimeSpan.FromSeconds(3)));
        var overCapsResult = await service.SubmitAsync(overCaps);
        Assert.Equal(JobSubmissionOutcome.ValidationFailed, overCapsResult.Outcome);
        Assert.Contains(overCapsResult.Errors, static e => e.Field == "demand[0].quantity");
        Assert.Contains(overCapsResult.Errors, static e => e.Field == "requestedLimits.candidateEvaluations");
        Assert.Contains(overCapsResult.Errors, static e => e.Field == "requestedLimits.executionTime");

        Assert.Equal(0, port.CallCount);
    }

    [Fact]
    public async Task Multiple_infeasible_rows_are_all_reported_in_order()
    {
        var port = new RecordingSubmissionPort();
        var service = new JobSubmissionService(port, DefaultLimits);
        var request = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces:
            [
                CreatePiece("OK", "50", 1),
                CreatePiece("KERF-FAIL", "99", 1),
                CreatePiece("LENGTH-FAIL", "105", 1)
            ]);

        var result = await service.SubmitAsync(request);

        Assert.Equal(JobSubmissionOutcome.ValidationFailed, result.Outcome);
        Assert.Equal(0, port.CallCount);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal("demand[1].length", result.Errors[0].Field);
        Assert.Contains("kerf", result.Errors[0].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("demand[2].length", result.Errors[1].Field);
        Assert.Contains("usable length", result.Errors[1].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Changed_server_defaults_keep_request_fingerprint_identical_and_forward_outcomes()
    {
        var port = new RecordingSubmissionPort();
        var limitsA = new ServerLimits(DemandLimits.Default, 1_000_000, TimeSpan.FromSeconds(10));
        var limitsB = new ServerLimits(DemandLimits.Default, 250_000, TimeSpan.FromSeconds(3));
        var serviceA = new JobSubmissionService(port, limitsA);
        var serviceB = new JobSubmissionService(port, limitsB);

        var requestA = CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "48", 1)],
            idempotencyKey: "replay-key");
        var first = await serviceA.SubmitAsync(requestA);
        var firstFingerprint = port.LastCommand!.RequestFingerprint;

        port.NextOutcome = JobAcceptanceOutcome.IdempotentReplay;
        var replay = await serviceB.SubmitAsync(CreateRequest(
            stockMm: "100",
            bladeMm: "3",
            mode: KerfAccountingMode.ActualCut,
            boundary: ActualCutBoundaryPolicy.RequireFullKerf,
            pieces: [CreatePiece("L1", "48", 1)],
            idempotencyKey: "replay-key"));

        Assert.Equal(JobSubmissionOutcome.Accepted, first.Outcome);
        Assert.Equal(JobSubmissionOutcome.IdempotentReplay, replay.Outcome);
        Assert.True(replay.IsSuccess);
        Assert.Equal(firstFingerprint, port.LastCommand!.RequestFingerprint);
        Assert.Equal(250_000, port.LastCommand.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(3), port.LastCommand.EffectiveLimits.ExecutionTime);

        port.NextOutcome = JobAcceptanceOutcome.IdempotencyConflict;
        var conflict = await serviceB.SubmitAsync(requestA);
        Assert.Equal(JobSubmissionOutcome.IdempotencyConflict, conflict.Outcome);
        Assert.False(conflict.IsSuccess);
        Assert.Null(conflict.Snapshot);
    }

    [Fact]
    public void Request_and_preflight_guards_reject_invalid_contract_arguments()
    {
        var settings = CreateSettings("100", "3", KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, "0", "0");
        var pieces = new[] { CreatePiece("L1", "50", 1) };

        Assert.Throws<ArgumentException>(delegate
        {
            _ = new JobSubmissionRequest(Guid.Empty, "key", "owner", "Steel", "Box", settings, pieces, null, SubmittedAtUtc);
        });
        Assert.Throws<ArgumentException>(delegate
        {
            _ = new JobSubmissionRequest(Guid.NewGuid(), "key", "   ", "Steel", "Box", settings, pieces, null, SubmittedAtUtc);
        });
        Assert.Throws<ArgumentException>(delegate
        {
            _ = new JobSubmissionRequest(Guid.NewGuid(), "key", "owner", "Steel", "Box", settings, pieces, null, SubmittedAtUtc.ToLocalTime());
        });
        Assert.False(JobSubmissionPreflightValidator.ValidateFreshBarFeasibility(null).IsSuccess);
    }

    private static JobSubmissionRequest CreateRequest(
        string stockMm,
        string bladeMm,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary,
        IEnumerable<RequiredPiece?> pieces,
        string idempotencyKey = "idem-preflight-1",
        string startTrimMm = "0",
        string endTrimMm = "0",
        RequestedExecutionLimits? requestedLimits = null,
        int schemaVersion = RequestFingerprintCalculator.SupportedSchemaVersion)
    {
        return new JobSubmissionRequest(
            Guid.NewGuid(),
            idempotencyKey,
            "trusted-owner",
            "Steel",
            "Box-40x40",
            CreateSettings(stockMm, bladeMm, mode, boundary, startTrimMm, endTrimMm),
            pieces,
            requestedLimits,
            SubmittedAtUtc,
            schemaVersion);
    }

    private static CuttingSettings CreateSettings(
        string stockMm,
        string bladeMm,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy boundary,
        string startTrimMm,
        string endTrimMm)
    {
        var mm = LengthUnit.Millimeter;
        return new CuttingSettings(
            mm,
            LengthOperations.Parse(stockMm, mm, allowZero: false),
            LengthOperations.Parse(bladeMm, mm, allowZero: true),
            mode,
            LengthOperations.Parse("10", mm, allowZero: true),
            LengthOperations.Parse(startTrimMm, mm, allowZero: true),
            LengthOperations.Parse(endTrimMm, mm, allowZero: true),
            boundary,
            OptimizationObjective.BarsThenWaste);
    }

    private static RequiredPiece CreatePiece(string lineId, string lengthMm, long quantity)
    {
        return new RequiredPiece(lineId, LengthOperations.Parse(lengthMm, LengthUnit.Millimeter, allowZero: false), quantity);
    }

    private sealed class RecordingSubmissionPort : IJobSubmissionPort
    {
        public int CallCount { get; private set; }

        public JobSubmissionCommand? LastCommand { get; private set; }

        public JobAcceptanceOutcome NextOutcome { get; set; } = JobAcceptanceOutcome.Accepted;

        public Task<JobAcceptanceResult> AcceptAsync(JobSubmissionCommand command, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastCommand = command;
            if (NextOutcome == JobAcceptanceOutcome.IdempotencyConflict)
            {
                return Task.FromResult(new JobAcceptanceResult(NextOutcome, null));
            }

            var snapshot = OptimizationJobState.CreateAccepted(
                command.JobId,
                command.IdempotencyKey,
                command.RequestFingerprint,
                command.TrustedOwner,
                command.Problem,
                command.EffectiveLimits,
                command.SubmittedAtUtc).ToStatusSnapshot();
            return Task.FromResult(new JobAcceptanceResult(NextOutcome, snapshot));
        }
    }
}
