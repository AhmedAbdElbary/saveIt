using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.IntegrationTests;

public class ApiContractMappingTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Strict_json_mapping_normalizes_equivalent_submissions_and_ignores_server_default_changes()
    {
        var jsonA = """
        {
          "schemaVersion": 1,
          "unit": "mm",
          "material": " Steel ",
          "profile": "Tube",
          "settings": {
            "stockLength": "0100.00",
            "bladeWidth": "3.0",
            "kerfAccountingMode": "ActualCut",
            "minReusableRemnant": "10.00"
          },
          "demand": [
            { "lineId": "B", "length": "49.00", "quantity": 1 },
            { "lineId": "A", "length": "048.0", "quantity": 1 }
          ]
        }
        """;
        var jsonB = """
        {
          "schemaVersion": 1,
          "unit": "mm",
          "material": "Steel",
          "profile": " Tube ",
          "settings": {
            "stockLength": "100",
            "bladeWidth": "3",
            "kerfAccountingMode": "ActualCut",
            "actualCutBoundaryPolicy": "RequireFullKerf",
            "startTrim": "0",
            "endTrim": "0.0",
            "minReusableRemnant": "10",
            "objective": "BarsThenWaste",
            "requestedLimits": null
          },
          "demand": [
            { "lineId": "A", "length": "48", "quantity": 1 },
            { "lineId": "B", "length": "49", "quantity": 1 }
          ]
        }
        """;

        var server1 = ServerLimits.Default;
        var server2 = new ServerLimits(DemandLimits.Default, 5_000_000, TimeSpan.FromSeconds(30));
        var jobId = Guid.NewGuid();

        var mappedA = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(jsonA), "key-1", jobId, "internal-owner", T0, server1);
        var mappedB = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(jsonB), "key-1", jobId, "internal-owner", T0, server2);

        Assert.True(mappedA.IsSuccess);
        Assert.True(mappedB.IsSuccess);
        Assert.Equal(mappedA.Command!.RequestFingerprint, mappedB.Command!.RequestFingerprint);
        Assert.Equal(1_000_000, mappedA.Command.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(5_000_000, mappedB.Command.EffectiveLimits.CandidateEvaluations);
    }

    [Fact]
    public void Strict_json_rejects_unknown_duplicate_null_and_numeric_length_properties()
    {
        var unknownProp = """
        {
          "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube", "extraField": true,
          "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
          "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
        }
        """;
        var duplicateProp = """
        {
          "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube",
          "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
          "demand": [ { "lineId": "A", "length": "48", "length": "49", "quantity": 1 } ]
        }
        """;
        var explicitNullOptional = """
        {
          "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube",
          "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "startTrim": null, "minReusableRemnant": "10" },
          "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
        }
        """;
        var numericLength = """
        {
          "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube",
          "settings": { "stockLength": 100, "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
          "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
        }
        """;

        var rUnknown = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(unknownProp), "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(rUnknown.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidJson, rUnknown.Error!.ErrorCode);
        Assert.Contains(rUnknown.Error.Errors, static e => e.Field == "extraField" && e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);

        var rDup = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(duplicateProp), "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(rDup.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidJson, rDup.Error!.ErrorCode);
        Assert.Contains(rDup.Error.Errors, static e => e.Field == "demand[0].length" && e.Code == ApiContractConstants.FieldErrorCodes.DuplicateProperty);

        var rNull = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(explicitNullOptional), "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(rNull.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, rNull.Error!.ErrorCode);
        Assert.Contains(rNull.Error.Errors, static e => e.Field == "settings.startTrim" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidFormat);

        var dottedTopLevelNull = """
        {
          "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube", "settings.startTrim": null,
          "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
          "demand": [ { "lineId": "A", "length": "48", "quantity": 1 } ]
        }
        """;
        var rDottedNull = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(dottedTopLevelNull), "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(rDottedNull.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidJson, rDottedNull.Error!.ErrorCode);
        Assert.Contains(rDottedNull.Error.Errors, static e => e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);

        var rNum = JobRequestMapper.ValidateAndMapSubmissionJson(Encoding.UTF8.GetBytes(numericLength), "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(rNum.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidJson, rNum.Error!.ErrorCode);
        Assert.Contains(rNum.Error.Errors, static e => e.Field == "settings.stockLength" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidFormat);
    }

    [Fact]
    public void Request_mapper_reports_canonical_field_paths_and_machine_error_codes()
    {
        var missingKey = JobRequestMapper.ValidateAndMapSubmissionJson("{}"u8, null, Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.Equal(ApiContractConstants.ErrorCodes.MissingIdempotencyKey, missingKey.Error!.ErrorCode);

        var paddedKey = JobRequestMapper.ValidateAndMapSubmissionJson("{}"u8, " key ", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidIdempotencyKey, paddedKey.Error!.ErrorCode);

        var invalidReq = new SubmitJobRequest(
            2,
            "mm",
            "Steel",
            "Tube",
            new JobSettingsRequest(
                "100",
                "3",
                "ConservativePerPiece",
                "AllowPartialKerfAtStockEnd",
                "0",
                "0",
                "0.001",
                "BarsThenWaste",
                new RequestedExecutionLimitsRequest(2_000_000, "00:00:15")),
            [
                new DemandRowRequest("L1", "50", 1),
                new DemandRowRequest("L1", "40", 1)
            ]);

        var result = JobRequestMapper.ValidateAndMapSubmission(invalidReq, "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(result.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, result.Error!.ErrorCode);
        Assert.Contains(result.Error.Errors, static e => e.Field == "schemaVersion" && e.Code == ApiContractConstants.FieldErrorCodes.UnsupportedSchemaVersion);
        Assert.Contains(result.Error.Errors, static e => e.Field == "settings.minReusableRemnant" && e.Code == ApiContractConstants.FieldErrorCodes.InvalidLengthPrecision);
        Assert.Contains(result.Error.Errors, static e => e.Field == "settings.actualCutBoundaryPolicy" && e.Code == ApiContractConstants.FieldErrorCodes.IncompatiblePolicy);
        Assert.Contains(result.Error.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        Assert.Contains(result.Error.Errors, static e => e.Field == "settings.requestedLimits.executionTime" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        Assert.Contains(result.Error.Errors, static e => e.Field == "demand[1].lineId" && e.Code == ApiContractConstants.FieldErrorCodes.DuplicateLineId);

        var rangeReq = invalidReq with
        {
            SchemaVersion = 1,
            Settings = new JobSettingsRequest("0", "99999999", "ActualCut", "RequireFullKerf", "0", "0", "10", "BarsThenWaste"),
            Demand = [new DemandRowRequest("L1", "50", 1)]
        };
        var rangeResult = JobRequestMapper.ValidateAndMapSubmission(rangeReq, "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(rangeResult.IsSuccess);
        var stockErr = Assert.Single(rangeResult.Error!.Errors, static e => e.Field == "settings.stockLength");
        Assert.Equal(ApiContractConstants.FieldErrorCodes.OutOfRange, stockErr.Code);
        Assert.Equal("Length must be greater than 0 and at most 10 km.", stockErr.Message);
        Assert.DoesNotContain("internalUnits", stockErr.Message, StringComparison.OrdinalIgnoreCase);

        var bladeErr = Assert.Single(rangeResult.Error.Errors, static e => e.Field == "settings.bladeWidth");
        Assert.Equal(ApiContractConstants.FieldErrorCodes.OutOfRange, bladeErr.Code);
        Assert.Equal("Length must be between 0 and 10 km inclusive.", bladeErr.Message);
    }

    [Fact]
    public void Minimal_request_round_trips_and_noncanonical_enums_and_invalid_surrogates_are_rejected()
    {
        // Omitted optional settings must serialize without explicit nulls so the minimal DTO round-trips.
        var minimal = new SubmitJobRequest(1, "mm", "Steel", "Tube",
            new JobSettingsRequest("100", "3", "ActualCut", null, null, null, "10", null),
            [new DemandRowRequest("A", "48", 1)]);
        var minimalJson = ApiJsonSerialization.Serialize(minimal);
        Assert.DoesNotContain("startTrim", minimalJson);
        Assert.DoesNotContain("objective", minimalJson);
        var roundTrip = JobRequestMapper.ValidateAndMapSubmissionJson(
            Encoding.UTF8.GetBytes(minimalJson), "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.True(roundTrip.IsSuccess);

        foreach (var badKerf in new[] { " 1", "ActualCut,ConservativePerPiece", "actualcut", "1" })
        {
            var req = minimal with { Settings = minimal.Settings! with { KerfAccountingMode = badKerf } };
            var mapped = JobRequestMapper.ValidateAndMapSubmission(req, "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
            Assert.False(mapped.IsSuccess);
            Assert.Contains(mapped.Error!.Errors, static e => e.Field == "settings.kerfAccountingMode" && e.Code == ApiContractConstants.FieldErrorCodes.UnsupportedEnumValue);
        }

        var surrogate = Encoding.UTF8.GetBytes("{\"\\uDEAD\":0}");
        var badUnicode = JobRequestMapper.ValidateAndMapSubmissionJson(surrogate, "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(badUnicode.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidJson, badUnicode.Error!.ErrorCode);
    }

    [Fact]
    public void Replay_identity_extraction_is_unaffected_when_server_ceilings_are_lowered()
    {
        var json = """
        {
          "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube",
          "settings": {
            "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10",
            "requestedLimits": { "candidateEvaluations": 1000000, "executionTime": "00:00:10" }
          },
          "demand": [
            { "lineId": "B", "length": "49", "quantity": 1 },
            { "lineId": "A", "length": "48", "quantity": 1 }
          ]
        }
        """;
        var utf8 = Encoding.UTF8.GetBytes(json);
        var higherServer = new ServerLimits(new DemandLimits(10, 100), 1_000_000, TimeSpan.FromSeconds(10));
        var loweredServer = new ServerLimits(new DemandLimits(1, 1), 500_000, TimeSpan.FromSeconds(5));

        var initialAdmission = JobRequestMapper.ValidateAndMapSubmissionJson(utf8, "replay-key", Guid.NewGuid(), "owner", T0, higherServer);
        Assert.True(initialAdmission.IsSuccess);

        var identityAfterLowering = JobRequestMapper.TryExtractSubmissionIdentityJson(utf8, "replay-key");
        Assert.True(identityAfterLowering.IsSuccess);
        Assert.Equal("replay-key", identityAfterLowering.IdempotencyKey);
        Assert.Equal(initialAdmission.Command!.RequestFingerprint, identityAfterLowering.Fingerprint!.Value);

        var newAdmissionAfterLowering = JobRequestMapper.ValidateAndMapSubmissionJson(utf8, "new-key", Guid.NewGuid(), "owner", T0, loweredServer);
        Assert.False(newAdmissionAfterLowering.IsSuccess);
        Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, newAdmissionAfterLowering.Error!.ErrorCode);
        Assert.Contains(newAdmissionAfterLowering.Error.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        Assert.Contains(newAdmissionAfterLowering.Error.Errors, static e => e.Field == "settings.requestedLimits.executionTime" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        Assert.Contains(newAdmissionAfterLowering.Error.Errors, static e => e.Field == "demand" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Non_positive_requested_limits_return_out_of_range_in_both_identity_and_admission_while_ceiling_violations_return_limit_exceeded()
    {
        var baseReq = new SubmitJobRequest(1, "mm", "Steel", "Tube",
            new JobSettingsRequest("100", "3", "ActualCut", "RequireFullKerf", "0", "0", "10", "BarsThenWaste"),
            [new DemandRowRequest("A", "48", 1)]);

        foreach (var (evals, time) in new[] { (0L, "00:00:00"), (-5L, "-00:00:01") })
        {
            var req = baseReq with { Settings = baseReq.Settings! with { RequestedLimits = new RequestedExecutionLimitsRequest(evals, time) } };
            var identity = JobRequestMapper.TryExtractSubmissionIdentity(req, "k1");
            var admission = JobRequestMapper.ValidateAndMapSubmission(req, "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);

            Assert.False(identity.IsSuccess);
            Assert.False(admission.IsSuccess);
            Assert.Equal(ApiContractConstants.FieldErrorCodes.OutOfRange,
                Assert.Single(identity.Error!.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations").Code);
            Assert.Equal(ApiContractConstants.FieldErrorCodes.OutOfRange,
                Assert.Single(identity.Error.Errors, static e => e.Field == "settings.requestedLimits.executionTime").Code);
            Assert.Equal(ApiContractConstants.FieldErrorCodes.OutOfRange,
                Assert.Single(admission.Error!.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations").Code);
            Assert.Equal(ApiContractConstants.FieldErrorCodes.OutOfRange,
                Assert.Single(admission.Error.Errors, static e => e.Field == "settings.requestedLimits.executionTime").Code);
        }

        var overCeiling = baseReq with
        {
            Settings = baseReq.Settings! with { RequestedLimits = new RequestedExecutionLimitsRequest(1_000_001, "00:00:11") }
        };
        var overResult = JobRequestMapper.ValidateAndMapSubmission(overCeiling, "k1", Guid.NewGuid(), "owner", T0, ServerLimits.Default);
        Assert.False(overResult.IsSuccess);
        Assert.Equal(ApiContractConstants.FieldErrorCodes.LimitExceeded,
            Assert.Single(overResult.Error!.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations").Code);
        Assert.Equal(ApiContractConstants.FieldErrorCodes.LimitExceeded,
            Assert.Single(overResult.Error.Errors, static e => e.Field == "settings.requestedLimits.executionTime").Code);
    }

    [Fact]
    public void Paging_cursor_codec_and_page_size_enforce_bounds_and_strict_format()
    {
        var cursor = new JobListCursor(T0, Guid.NewGuid());
        var token = PagingCursorCodec.Encode(cursor);
        Assert.True(PagingCursorCodec.TryDecode(token, out var decoded, out var err));
        Assert.Null(err);
        Assert.Equal(cursor, decoded);

        Assert.True(PagingCursorCodec.TryDecode(null, out var omitted, out _));
        Assert.Null(omitted);
        Assert.False(PagingCursorCodec.TryDecode("bad-token==", out _, out var badErr));
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidCursor, badErr!.ErrorCode);
        Assert.False(PagingCursorCodec.TryDecode(Convert.ToBase64String(Encoding.UTF8.GetBytes("v2|2026-12-16T12:00:00Z|" + Guid.NewGuid())), out _, out _));

        foreach (var invalidCursor in new[] { string.Empty, " " + token, token + "\n", token[..10] + " " + token[10..], token + "\t", new string('A', 200), new string('A', 10_000) })
        {
            Assert.False(PagingCursorCodec.TryDecode(invalidCursor, out var rejected, out var cursorErr));
            Assert.Null(rejected);
            Assert.Equal(ApiContractConstants.ErrorCodes.InvalidCursor, cursorErr!.ErrorCode);
        }

        Assert.True(PagingCursorCodec.ValidatePageSize(null, out var defSize, out _));
        Assert.Equal(25, defSize);
        Assert.True(PagingCursorCodec.ValidatePageSize(100, out var maxSize, out _));
        Assert.Equal(100, maxSize);
        Assert.False(PagingCursorCodec.ValidatePageSize(0, out _, out var lowErr));
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidPageSize, lowErr!.ErrorCode);
        Assert.False(PagingCursorCodec.ValidatePageSize(101, out _, out var highErr));
        Assert.Equal(ApiContractConstants.ErrorCodes.InvalidPageSize, highErr!.ErrorCode);
    }

    [Fact]
    public void Response_mapper_handles_lifecycle_outcomes_large_totals_interrupted_plans_and_audit_evidence()
    {
        var jobId = Guid.NewGuid();
        var unit = LengthUnit.Meter;
        var stock = LengthOperations.Parse("10000", unit, allowZero: false); // 10 km -> 16,000,000,000 internal units
        var pieceLen = LengthOperations.Parse("5000", unit, allowZero: false);
        var settings = new CuttingSettings(unit, stock, default, KerfAccountingMode.ActualCut, default);
        var problem = CuttingProblemFactory.Create("Steel", "Beam", settings,
            [new RequiredPiece("B-2", pieceLen, 1), new RequiredPiece("A-1", pieceLen, 1)]).Value!;
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(100, TimeSpan.FromSeconds(5))).Value!;

        // Build a 2-bar plan (total stock = 20 km = 32,000,000,000 > MaxInternalUnits) with cancellation overriding Completed.
        var candidate = CuttingPlanCandidate.FromProblem(problem,
            [new CandidateBar([new CandidatePlacement("A-1", 0, pieceLen)]), new CandidateBar([new CandidatePlacement("B-2", 0, pieceLen)])],
            "HeuristicA", "1.0.0", SolverTerminationReason.Completed);
        var plan = CuttingPlanValidator.Validate(problem, candidate).Value!;

        var committed = new CommittedJobResult(jobId, JobStatus.Cancelled, JobTerminationReason.Cancelled,
            SolverTerminationReason.Completed, limits, plan, T0.AddSeconds(10));
        var resultOutcome = JobResponseMapper.MapResult(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.Available, JobStatus.Cancelled, JobTerminationReason.Cancelled, null, committed));
        Assert.Equal(200, resultOutcome.StatusCode);
        Assert.Equal("Cancelled", resultOutcome.Body!.Status);
        Assert.Equal("Cancelled", resultOutcome.Body.TerminationReason);
        Assert.Equal("Completed", resultOutcome.Body.SolverTerminationReason);
        Assert.False(resultOutcome.Body.OptimalityProven);
        Assert.Equal(32_000_000_000, resultOutcome.Body.Totals.TotalStockInternalUnits);
        Assert.Equal(["A-1", "B-2"], resultOutcome.Body.Demand.Select(static d => d.LineId).ToArray());

        // Serialization golden round-trip for JobResultResponse and ApiProblemDetails
        var resultJson = ApiJsonSerialization.Serialize(resultOutcome.Body);
        using var resultDoc = JsonDocument.Parse(resultJson);
        Assert.Equal(1, resultDoc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Completed", resultDoc.RootElement.GetProperty("solverTerminationReason").GetString());
        Assert.Equal(32_000_000_000, resultDoc.RootElement.GetProperty("totals").GetProperty("totalStockInternalUnits").GetInt64());

        // Non-available result outcomes & conflict/cancel/status/list mappings
        Assert.Equal(404, JobResponseMapper.MapResult(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.NotFound, null, null, null, null)).StatusCode);
        Assert.Equal(409, JobResponseMapper.MapResult(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.NotTerminal, JobStatus.Running, null, null, null)).StatusCode);
        Assert.Equal(404, JobResponseMapper.MapResult(new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.TerminalWithoutPlan, JobStatus.Failed, JobTerminationReason.Failed, JobFailureReason.SolverFailed, null)).StatusCode);

        var pendingStatus = new JobStatusSnapshot(jobId, "internal-owner", JobStatus.Running,
            new JobInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(5)), null, null, null, true, 1, false, T0, T0.AddSeconds(5), null);
        var statusDto = JobResponseMapper.MapStatus(pendingStatus);
        Assert.Equal(T0.AddSeconds(5), statusDto.CancellationRequestedAtUtc);
        Assert.Equal(T0.AddSeconds(5), statusDto.UpdatedAtUtc);

        var accepted = JobResponseMapper.MapSubmission(new JobAcceptanceResult(JobAcceptanceOutcome.Accepted, pendingStatus));
        Assert.Equal(202, accepted.StatusCode);
        Assert.False(accepted.Body!.IsIdempotentReplay);
        var replayed = JobResponseMapper.MapSubmission(new JobAcceptanceResult(JobAcceptanceOutcome.IdempotentReplay, pendingStatus));
        Assert.Equal(202, replayed.StatusCode);
        Assert.True(replayed.Body!.IsIdempotentReplay);
        Assert.Equal(409, JobResponseMapper.MapSubmission(new JobAcceptanceResult(JobAcceptanceOutcome.IdempotencyConflict, null)).StatusCode);

        var listDto = JobResponseMapper.MapList(new JobListPage(
            [new JobSummarySnapshot(jobId, "internal-owner", "Steel", "Beam", 2, JobStatus.Queued, null, null, false, 0, false, T0, T0, null)],
            new JobListCursor(T0, jobId),
            hasMore: true), 25);
        Assert.Single(listDto.Items);
        Assert.True(listDto.HasMore);
        Assert.NotNull(listDto.NextCursor);

        Assert.Equal(404, JobResponseMapper.MapCancellation(new InterruptionRecordResult(InterruptionRecordOutcome.NotFound, null)).StatusCode);
        Assert.Equal(200, JobResponseMapper.MapCancellation(new InterruptionRecordResult(InterruptionRecordOutcome.InterruptionRecordedPending, pendingStatus)).StatusCode);
        Assert.Equal(409, JobResponseMapper.MapCancellation(new InterruptionRecordResult(InterruptionRecordOutcome.FenceOrLeaseInvalid, null)).StatusCode);

        // First durable interruption wins (Timeout recorded first beats later Cancellation; never infer eligibility from Queued).
        var queuedClaimed = OptimizationJobState.CreateAccepted(jobId, "k", "fp", "internal-owner", problem, limits, T0)
            .TryClaimAttempt(Guid.NewGuid(), T0.AddSeconds(1)).Value!;
        var queuedDto = JobResponseMapper.MapUsageAudit(queuedClaimed.ToUsageAudit());
        Assert.False(queuedDto.IsEligible);
        Assert.Equal("Queued", queuedDto.Status);
        var started = queuedClaimed.TryCommitStart(queuedClaimed.ActiveAttemptId!.Value, 1, "HeuristicA", "1.0.0", T0.AddSeconds(2)).Value!;
        var timeoutFirst = started.RecordInterruption(JobInterruptionKind.Timeout, T0.AddSeconds(3)).Value!;
        Assert.Equal(TransitionFailureReason.InterruptionAlreadyRecorded, timeoutFirst.RecordInterruption(JobInterruptionKind.Cancellation, T0.AddSeconds(4)).FailureReason);
        var timeoutStatusDto = JobResponseMapper.MapStatus(timeoutFirst.ToStatusSnapshot());
        Assert.Null(timeoutStatusDto.CancellationRequestedAtUtc);

        // TA-039 & usage audit evidence: distinct attempt IDs, NotStarted/Unknown/Executed, null durations, no copied provenance on unstarted retry.
        var a1 = Guid.NewGuid();
        var a2 = Guid.NewGuid();
        var a3 = Guid.NewGuid();
        var audit = new JobUsageAudit(
            jobId, "internal-owner", true, T0.AddSeconds(2), 2, limits, JobStatus.Cancelled,
            JobTerminationReason.Cancelled, null, null, "HeuristicA", "1.0.0", T0, T0.AddSeconds(12),
            [
                new JobAttemptAudit(a1, 1, 1, AttemptStatus.InfrastructureInterrupted,
                    T0.AddSeconds(1), T0.AddSeconds(2), T0.AddSeconds(3), SolverExecutionEvidence.Executed,
                    TimeSpan.FromSeconds(1), SolverTerminationReason.Failed, "HeuristicA", "1.0.0", "crash-1"),
                new JobAttemptAudit(a2, 2, 2, AttemptStatus.InfrastructureInterrupted,
                    T0.AddSeconds(4), T0.AddSeconds(5), T0.AddSeconds(6), SolverExecutionEvidence.Unknown,
                    null, null, "HeuristicA", "1.0.0", "crash-2"),
                new JobAttemptAudit(a3, 3, 3, AttemptStatus.Cancelled,
                    T0.AddSeconds(11), null, T0.AddSeconds(12), SolverExecutionEvidence.NotStarted,
                    null, null, null, null, "cancelled before start")
            ]);

        var auditDto = JobResponseMapper.MapUsageAudit(audit);
        Assert.True(auditDto.IsEligible);
        Assert.Equal(3, auditDto.Attempts.Count);
        Assert.Equal([a1, a2, a3], auditDto.Attempts.Select(static a => a.AttemptId).ToArray());
        Assert.Equal(["Executed", "Unknown", "NotStarted"], auditDto.Attempts.Select(static a => a.ExecutionEvidence).ToArray());
        Assert.Equal("00:00:01", auditDto.Attempts[0].ExecutionDuration);
        Assert.Null(auditDto.Attempts[1].ExecutionDuration);
        Assert.Null(auditDto.Attempts[2].ExecutionDuration);
        Assert.Null(auditDto.Attempts[2].AlgorithmName);
        Assert.Null(auditDto.Attempts[2].AlgorithmVersion);
        Assert.DoesNotContain("fenceToken", ApiJsonSerialization.Serialize(auditDto), StringComparison.OrdinalIgnoreCase);
    }
}
