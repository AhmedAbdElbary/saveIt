using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Http;
using CuttingOptimizer.Web.Workers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class JobEndpointsIntegrationTests
{
    private static readonly TimeSpan EndToEndTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;

    public JobEndpointsIntegrationTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Post_jobs_accepts_durably_returns_202_with_location_and_uses_trusted_server_owner()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, ownerId: "trusted-ops-team", enableWorker: false);
        using var client = factory.CreateClient();

        using var request = CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), "submit-accept-001");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var submitted = await ReadJsonAsync<JobSubmissionResponse>(response);
        Assert.Equal(ApiContractConstants.SchemaVersion, submitted.SchemaVersion);
        Assert.NotEqual(Guid.Empty, submitted.JobId);
        Assert.Equal("Queued", submitted.Status);
        Assert.False(submitted.IsIdempotentReplay);
        Assert.Equal(DateTimeKind.Utc, submitted.CreatedAtUtc.Kind);
        Assert.Equal($"/api/v1/jobs/{submitted.JobId:D}", response.Headers.Location?.OriginalString);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        var persisted = await verifyDb.Jobs.AsNoTracking().SingleAsync(job => job.JobId == submitted.JobId);
        Assert.Equal("trusted-ops-team", persisted.TrustedOwner);
        Assert.Equal("submit-accept-001", persisted.IdempotencyKey);
        Assert.Equal(JobStatus.Queued, persisted.Status);
    }

    [Fact]
    public async Task Post_jobs_replays_normalized_equivalent_requests_and_rejects_conflicts_with_409()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false);
        using var client = factory.CreateClient();

        var originalJson = BuildValidSubmitJson(
            stockLength: "100",
            demandJson: """[{ "lineId": "B", "length": "49", "quantity": 1 }, { "lineId": "A", "length": "48", "quantity": 1 }]""");
        var normalizedReplayJson = BuildValidSubmitJson(
            stockLength: "100.00",
            demandJson: """[{ "lineId": "A", "length": "48.0", "quantity": 1 }, { "lineId": "B", "length": "49.00", "quantity": 1 }]""");
        var conflictingJson = BuildValidSubmitJson(
            stockLength: "100",
            demandJson: """[{ "lineId": "A", "length": "47", "quantity": 1 }, { "lineId": "B", "length": "49", "quantity": 1 }]""");

        using var firstResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", originalJson, "replay-norm-key"));
        Assert.Equal(HttpStatusCode.Accepted, firstResp.StatusCode);
        var first = await ReadJsonAsync<JobSubmissionResponse>(firstResp);
        Assert.False(first.IsIdempotentReplay);

        using var replayResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", normalizedReplayJson, "replay-norm-key"));
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        Assert.Equal($"/api/v1/jobs/{first.JobId:D}", replayResp.Headers.Location?.OriginalString);
        var replay = await ReadJsonAsync<JobSubmissionResponse>(replayResp);
        Assert.True(replay.IsIdempotentReplay);
        Assert.Equal(first.JobId, replay.JobId);
        Assert.Equal(first.CreatedAtUtc, replay.CreatedAtUtc);

        using var conflictResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", conflictingJson, "replay-norm-key"));
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        Assert.Null(conflictResp.Headers.Location);
        var conflict = await ReadProblemAsync(conflictResp);
        AssertProblemEnvelope(conflict, 409, ApiContractConstants.ErrorCodes.IdempotencyKeyConflict);

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(1, await verifyDb.Jobs.CountAsync());
    }

    [Fact]
    public async Task Post_jobs_replays_original_job_when_server_defaults_change_or_ceilings_tighten_and_rejects_new_over_limit_submissions()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var payloadWithExplicitLimits = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": {
                "stockLength": "100",
                "bladeWidth": "3",
                "kerfAccountingMode": "ActualCut",
                "minReusableRemnant": "10",
                "requestedLimits": { "candidateEvaluations": 500000, "executionTime": "00:00:08" }
              },
              "demand": [
                { "lineId": "A", "length": "48", "quantity": 1 },
                { "lineId": "B", "length": "49", "quantity": 1 }
              ]
            }
            """;
        var payloadWithOmittedLimits = BuildValidSubmitJson();

        JobSubmissionResponse explicitJob;
        JobSubmissionResponse omittedJob;
        await using (var higherFactory = CreateWebFactory(
            db.ConnectionString,
            enableWorker: false,
            limitsOverrides: new Dictionary<string, string?>
            {
                ["OptimizationLimits:MaximumDemandRows"] = "10",
                ["OptimizationLimits:MaximumExpandedPieces"] = "100",
                ["OptimizationLimits:MaximumCandidateEvaluations"] = "1000000",
                ["OptimizationLimits:MaximumExecutionTime"] = "00:00:10"
            }))
        {
            using var client = higherFactory.CreateClient();
            using var r1 = await client.SendAsync(CreatePostJson("/api/v1/jobs", payloadWithExplicitLimits, "tight-key-explicit"));
            Assert.Equal(HttpStatusCode.Accepted, r1.StatusCode);
            explicitJob = await ReadJsonAsync<JobSubmissionResponse>(r1);

            using var r2 = await client.SendAsync(CreatePostJson("/api/v1/jobs", payloadWithOmittedLimits, "tight-key-omitted"));
            Assert.Equal(HttpStatusCode.Accepted, r2.StatusCode);
            omittedJob = await ReadJsonAsync<JobSubmissionResponse>(r2);
        }

        await using (var tighterFactory = CreateWebFactory(
            db.ConnectionString,
            enableWorker: false,
            limitsOverrides: new Dictionary<string, string?>
            {
                ["OptimizationLimits:MaximumDemandRows"] = "1",
                ["OptimizationLimits:MaximumExpandedPieces"] = "1",
                ["OptimizationLimits:MaximumCandidateEvaluations"] = "1000",
                ["OptimizationLimits:MaximumExecutionTime"] = "00:00:02"
            }))
        {
            using var client = tighterFactory.CreateClient();

            // D1 Option B: identical replay succeeds even though current ceilings are stricter than original submission.
            using var explicitReplayResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", payloadWithExplicitLimits, "tight-key-explicit"));
            Assert.Equal(HttpStatusCode.Accepted, explicitReplayResp.StatusCode);
            Assert.Equal($"/api/v1/jobs/{explicitJob.JobId:D}", explicitReplayResp.Headers.Location?.OriginalString);
            var explicitReplay = await ReadJsonAsync<JobSubmissionResponse>(explicitReplayResp);
            Assert.True(explicitReplay.IsIdempotentReplay);
            Assert.Equal(explicitJob.JobId, explicitReplay.JobId);

            // Replay with omitted requestedLimits remains identical even when default server ceilings changed.
            using var omittedReplayResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", payloadWithOmittedLimits, "tight-key-omitted"));
            Assert.Equal(HttpStatusCode.Accepted, omittedReplayResp.StatusCode);
            var omittedReplay = await ReadJsonAsync<JobSubmissionResponse>(omittedReplayResp);
            Assert.True(omittedReplay.IsIdempotentReplay);
            Assert.Equal(omittedJob.JobId, omittedReplay.JobId);

            // Conflicting payload under the existing key still returns 409 even under tightened ceilings.
            var conflicting = BuildValidSubmitJson(stockLength: "120");
            using var conflictResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", conflicting, "tight-key-explicit"));
            Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
            Assert.Null(conflictResp.Headers.Location);
            AssertProblemEnvelope(await ReadProblemAsync(conflictResp), 409, ApiContractConstants.ErrorCodes.IdempotencyKeyConflict);

            // Brand-new key violating tightened ceilings is rejected with 400 limit_exceeded and persists nothing.
            using var newOverLimitResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", payloadWithExplicitLimits, "tight-key-brand-new"));
            Assert.Equal(HttpStatusCode.BadRequest, newOverLimitResp.StatusCode);
            var overLimitProblem = await ReadProblemAsync(newOverLimitResp);
            AssertProblemEnvelope(overLimitProblem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
            Assert.Contains(overLimitProblem.Errors, static e => e.Field == "demand" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
            Assert.Contains(overLimitProblem.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
            Assert.Contains(overLimitProblem.Errors, static e => e.Field == "settings.requestedLimits.executionTime" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(2, await verifyDb.Jobs.CountAsync());
    }

    [Fact]
    public async Task Post_jobs_rejects_replay_when_trusted_owner_changes_and_handles_concurrent_identical_requests()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using (var ownerAFactory = CreateWebFactory(db.ConnectionString, ownerId: "owner-a", enableWorker: false))
        {
            using var client = ownerAFactory.CreateClient();
            var tasks = Enumerable.Range(0, 4).Select(_ =>
            {
                return client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), "concurrent-same-key"));
            }).ToArray();

            var responses = await Task.WhenAll(tasks);
            try
            {
                var bodies = new List<JobSubmissionResponse>(responses.Length);
                foreach (var resp in responses)
                {
                    Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                    var body = await ReadJsonAsync<JobSubmissionResponse>(resp);
                    Assert.Equal($"/api/v1/jobs/{body.JobId:D}", resp.Headers.Location?.OriginalString);
                    bodies.Add(body);
                }

                Assert.Single(bodies.Select(static b => b.JobId).Distinct());
                Assert.Equal(1, bodies.Count(static b => !b.IsIdempotentReplay));
                Assert.Equal(3, bodies.Count(static b => b.IsIdempotentReplay));
            }
            finally
            {
                foreach (var resp in responses)
                {
                    resp.Dispose();
                }
            }
        }

        await using (var ownerBFactory = CreateWebFactory(db.ConnectionString, ownerId: "owner-b", enableWorker: false))
        {
            using var client = ownerBFactory.CreateClient();
            using var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), "concurrent-same-key"));
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            Assert.Null(resp.Headers.Location);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 409, ApiContractConstants.ErrorCodes.IdempotencyKeyConflict);
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(1, await verifyDb.Jobs.CountAsync());
    }

    [Fact]
    public async Task Post_jobs_enforces_strict_input_ta015_fresh_bar_payload_size_and_media_type_with_zero_persisted_rows()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false);
        using var client = factory.CreateClient();

        // Missing Idempotency-Key.
        using (var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), idempotencyKey: null)))
        {
            AssertProblemEnvelope(await ReadProblemAsync(resp), 400, ApiContractConstants.ErrorCodes.MissingIdempotencyKey);
        }

        // Duplicate Idempotency-Key header.
        using (var req = CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), idempotencyKey: "dup-1"))
        {
            req.Headers.Add(ApiContractConstants.IdempotencyKeyHeaderName, "dup-2");
            using var resp = await client.SendAsync(req);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 400, ApiContractConstants.ErrorCodes.InvalidIdempotencyKey);
        }

        // Client owner override attempt via unknown property.
        var ownerInjectedJson = """
            {
              "schemaVersion": 1, "unit": "mm", "material": "Steel", "profile": "Tube",
              "ownerId": "spoofed-owner",
              "settings": { "stockLength": "100", "bladeWidth": "3", "kerfAccountingMode": "ActualCut", "minReusableRemnant": "10" },
              "demand": [{ "lineId": "A", "length": "48", "quantity": 1 }]
            }
            """;
        using (var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", ownerInjectedJson, "bad-owner-key")))
        {
            var problem = await ReadProblemAsync(resp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.InvalidJson);
            Assert.Contains(problem.Errors, static e => e.Field == "ownerId" && e.Code == ApiContractConstants.FieldErrorCodes.UnknownProperty);
        }

        // TA-015: 99 on 100 with K=3 ActualCut/RequireFullKerf is infeasible on a fresh bar.
        var fullKerfInfeasible = BuildValidSubmitJson(
            stockLength: "100",
            kerfMode: "ActualCut",
            boundaryPolicy: "RequireFullKerf",
            demandJson: """[{ "lineId": "A", "length": "99", "quantity": 1 }]""");
        using (var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", fullKerfInfeasible, "ta015-full-99")))
        {
            var problem = await ReadProblemAsync(resp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
            Assert.Contains(problem.Errors, static e => e.Field == "demand[0].length" && e.Code == ApiContractConstants.FieldErrorCodes.InfeasibleFreshBar);
        }

        // TA-015: 100 on 100 with K=3 ConservativePerPiece is infeasible on a fresh bar.
        var conservativeInfeasible = BuildValidSubmitJson(
            stockLength: "100",
            kerfMode: "ConservativePerPiece",
            demandJson: """[{ "lineId": "A", "length": "100", "quantity": 1 }]""");
        using (var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", conservativeInfeasible, "ta015-cons-100")))
        {
            var problem = await ReadProblemAsync(resp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
            Assert.Contains(problem.Errors, static e => e.Field == "demand[0].length" && e.Code == ApiContractConstants.FieldErrorCodes.InfeasibleFreshBar);
        }

        // Incompatible conservative + partial policy.
        var incompatiblePolicy = BuildValidSubmitJson(
            stockLength: "100",
            kerfMode: "ConservativePerPiece",
            boundaryPolicy: "AllowPartialKerfAtStockEnd");
        using (var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", incompatiblePolicy, "bad-policy-key")))
        {
            var problem = await ReadProblemAsync(resp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
            Assert.Contains(problem.Errors, static e => e.Code == ApiContractConstants.FieldErrorCodes.IncompatiblePolicy);
        }

        // Payload exceeding 1 MiB -> 413 payload_too_large.
        var oversized = new string(' ', ApiContractConstants.MaxRequestBodyBytes + 1);
        using (var resp = await client.SendAsync(CreatePostJson("/api/v1/jobs", oversized, "too-big-key")))
        {
            AssertProblemEnvelope(await ReadProblemAsync(resp), 413, ApiContractConstants.ErrorCodes.PayloadTooLarge);
        }

        // Non-JSON Content-Type -> 415 unsupported_media_type.
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/jobs")
        {
            Content = new StringContent("plain text", Encoding.UTF8, "text/plain")
        })
        {
            req.Headers.Add(ApiContractConstants.IdempotencyKeyHeaderName, "bad-media-key");
            using var resp = await client.SendAsync(req);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 415, "unsupported_media_type");
        }

        await using var verifyDb = PersistedJobSeedBuilder.CreateDbContext(db);
        Assert.Equal(0, await verifyDb.Jobs.CountAsync());
    }

    [Fact]
    public async Task Get_jobs_lists_bounded_pages_with_deterministic_keyset_order_and_strict_query_validation()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        var ids = new[]
        {
            Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Guid.Parse("00000000-0000-0000-0000-000000000002"),
            Guid.Parse("00000000-0000-0000-0000-000000000003"),
            Guid.Parse("00000000-0000-0000-0000-000000000004"),
            Guid.Parse("00000000-0000-0000-0000-000000000005")
        };

        await using (var seedDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            // Two jobs share t0+2s to verify secondary descending jobId tie-breaking.
            await PersistedJobSeedBuilder.CreateQueuedJob(jobId: ids[0], idempotencyKey: "page-1", createdAtUtc: t0.AddSeconds(1)).SaveAsync(seedDb);
            await PersistedJobSeedBuilder.CreateQueuedJob(jobId: ids[1], idempotencyKey: "page-2", createdAtUtc: t0.AddSeconds(2)).SaveAsync(seedDb);
            await PersistedJobSeedBuilder.CreateQueuedJob(jobId: ids[2], idempotencyKey: "page-3", createdAtUtc: t0.AddSeconds(2)).SaveAsync(seedDb);
            await PersistedJobSeedBuilder.CreateQueuedJob(jobId: ids[3], idempotencyKey: "page-4", createdAtUtc: t0.AddSeconds(3)).SaveAsync(seedDb);
            await PersistedJobSeedBuilder.CreateQueuedJob(jobId: ids[4], idempotencyKey: "page-5", createdAtUtc: t0.AddSeconds(4)).SaveAsync(seedDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false);
        using var client = factory.CreateClient();

        // Default pageSize = 25 returns all 5 in descending order.
        using (var defaultResp = await client.GetAsync("/api/v1/jobs"))
        {
            Assert.Equal(HttpStatusCode.OK, defaultResp.StatusCode);
            var list = await ReadJsonAsync<JobListResponse>(defaultResp);
            Assert.Equal(ApiContractConstants.DefaultPageSize, list.PageSize);
            Assert.False(list.HasMore);
            Assert.Null(list.NextCursor);
            Assert.Equal([ids[4], ids[3], ids[2], ids[1], ids[0]], list.Items.Select(static i => i.JobId).ToArray());
        }

        // Cursor traversal with pageSize = 2.
        var collected = new List<Guid>();
        string? cursor = null;
        for (var pageIndex = 0; pageIndex < 3; pageIndex++)
        {
            var url = cursor is null ? "/api/v1/jobs?pageSize=2" : $"/api/v1/jobs?pageSize=2&cursor={Uri.EscapeDataString(cursor)}";
            using var resp = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var page = await ReadJsonAsync<JobListResponse>(resp);
            Assert.Equal(2, page.PageSize);
            collected.AddRange(page.Items.Select(static i => i.JobId));

            if (pageIndex < 2)
            {
                Assert.True(page.HasMore);
                Assert.NotNull(page.NextCursor);
                cursor = page.NextCursor;
            }
            else
            {
                Assert.False(page.HasMore);
                Assert.Null(page.NextCursor);
            }
        }

        Assert.Equal([ids[4], ids[3], ids[2], ids[1], ids[0]], collected);

        // Strict query validation errors.
        foreach (var badUrl in new[]
        {
            "/api/v1/jobs?pageSize=0",
            "/api/v1/jobs?pageSize=-1",
            "/api/v1/jobs?pageSize=101",
            "/api/v1/jobs?pageSize=abc",
            "/api/v1/jobs?pageSize=1.5",
            "/api/v1/jobs?pageSize=+5",
            "/api/v1/jobs?pageSize=",
            "/api/v1/jobs?pageSize=10&pageSize=20"
        })
        {
            using var resp = await client.GetAsync(badUrl);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 400, ApiContractConstants.ErrorCodes.InvalidPageSize);
        }

        foreach (var badCursorUrl in new[]
        {
            "/api/v1/jobs?cursor=",
            "/api/v1/jobs?cursor=not-valid!!!",
            "/api/v1/jobs?cursor=YWJj&cursor=ZGVm"
        })
        {
            using var resp = await client.GetAsync(badCursorUrl);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 400, ApiContractConstants.ErrorCodes.InvalidCursor);
        }
    }

    [Fact]
    public async Task Status_result_and_usage_endpoints_enforce_lifecycle_semantics_and_truthful_audit()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var t0 = new DateTime(2026, 12, 26, 11, 0, 0, DateTimeKind.Utc);
        var queued = PersistedJobSeedBuilder.CreateQueuedJob(idempotencyKey: "state-queued", createdAtUtc: t0);
        var claimedUnstarted = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(idempotencyKey: "state-claimed", createdAtUtc: t0.AddSeconds(1));
        var running = PersistedJobSeedBuilder.CreateRunningJob(idempotencyKey: "state-running", createdAtUtc: t0.AddSeconds(2));
        var failed = PersistedJobSeedBuilder.CreateFailedJob(idempotencyKey: "state-failed", createdAtUtc: t0.AddSeconds(3));
        var cancelledWithPlan = PersistedJobSeedBuilder.CreateCancelledJob(idempotencyKey: "state-cancel-plan", createdAtUtc: t0.AddSeconds(4), started: true, retainPlan: true);
        var cancelledNoPlan = PersistedJobSeedBuilder.CreateCancelledJob(idempotencyKey: "state-cancel-noplan", createdAtUtc: t0.AddSeconds(5), started: true, retainPlan: false);
        var succeeded = PersistedJobSeedBuilder.CreateSucceededJob(idempotencyKey: "state-succeeded", createdAtUtc: t0.AddSeconds(6));

        await using (var seedDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(seedDb);
            await claimedUnstarted.SaveAsync(seedDb);
            await running.SaveAsync(seedDb);
            await failed.SaveAsync(seedDb);
            await cancelledWithPlan.SaveAsync(seedDb);
            await cancelledNoPlan.SaveAsync(seedDb);
            await succeeded.SaveAsync(seedDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false);
        using var client = factory.CreateClient();

        var missingId = Guid.NewGuid();
        foreach (var suffix in new[] { "", "/result", "/usage" })
        {
            using var invalidResp = await client.GetAsync($"/api/v1/jobs/not-a-guid{suffix}");
            AssertProblemEnvelope(await ReadProblemAsync(invalidResp), 400, ApiContractConstants.ErrorCodes.InvalidJobId);

            using var missingResp = await client.GetAsync($"/api/v1/jobs/{missingId:D}{suffix}");
            AssertProblemEnvelope(await ReadProblemAsync(missingResp), 404, ApiContractConstants.ErrorCodes.JobNotFound);
        }

        // Unfinished jobs -> 409 job_not_terminal on /result.
        foreach (var nonTerminalId in new[] { queued.Job.JobId, claimedUnstarted.Job.JobId, running.Job.JobId })
        {
            using var resultResp = await client.GetAsync($"/api/v1/jobs/{nonTerminalId:D}/result");
            AssertProblemEnvelope(await ReadProblemAsync(resultResp), 409, ApiContractConstants.ErrorCodes.JobNotTerminal);
        }

        // Terminal without retained plan -> 404 result_not_available.
        foreach (var noPlanId in new[] { failed.Job.JobId, cancelledNoPlan.Job.JobId })
        {
            using var resultResp = await client.GetAsync($"/api/v1/jobs/{noPlanId:D}/result");
            AssertProblemEnvelope(await ReadProblemAsync(resultResp), 404, ApiContractConstants.ErrorCodes.ResultNotAvailable);
        }

        // Status snapshot check.
        using (var statusResp = await client.GetAsync($"/api/v1/jobs/{succeeded.Job.JobId:D}"))
        {
            Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
            var status = await ReadJsonAsync<JobStatusResponse>(statusResp);
            Assert.Equal(succeeded.Job.JobId, status.JobId);
            Assert.Equal("Succeeded", status.Status);
            Assert.True(status.HasRetainedPlan);
            Assert.Equal(1, status.AttemptCount);
        }

        // Succeeded result preserves immutable settings, totals, and optimalityProven = false.
        using (var okResultResp = await client.GetAsync($"/api/v1/jobs/{succeeded.Job.JobId:D}/result"))
        {
            Assert.Equal(HttpStatusCode.OK, okResultResp.StatusCode);
            var result = await ReadJsonAsync<JobResultResponse>(okResultResp);
            Assert.Equal("Succeeded", result.Status);
            Assert.Equal("Completed", result.TerminationReason);
            Assert.False(result.OptimalityProven);
            Assert.Equal("mm", result.Unit);
            Assert.NotEmpty(result.Bars);
            Assert.Equal(
                result.Totals.TotalStockInternalUnits,
                result.Totals.TotalTrimsInternalUnits
                + result.Totals.TotalPiecesInternalUnits
                + result.Totals.TotalAccountedKerfInternalUnits
                + result.Totals.TotalRemainingInternalUnits);
        }

        // Cancelled with retained plan preserves interrupted status + optimalityProven = false.
        using (var cancelResultResp = await client.GetAsync($"/api/v1/jobs/{cancelledWithPlan.Job.JobId:D}/result"))
        {
            Assert.Equal(HttpStatusCode.OK, cancelResultResp.StatusCode);
            var result = await ReadJsonAsync<JobResultResponse>(cancelResultResp);
            Assert.Equal("Cancelled", result.Status);
            Assert.False(result.OptimalityProven);
            Assert.NotEmpty(result.Bars);
        }

        // Usage audit: claimed-but-unstarted stays ineligible with NotStarted and null duration.
        using (var preStartUsageResp = await client.GetAsync($"/api/v1/jobs/{claimedUnstarted.Job.JobId:D}/usage"))
        {
            Assert.Equal(HttpStatusCode.OK, preStartUsageResp.StatusCode);
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(preStartUsageResp);
            Assert.False(usage.IsEligible);
            Assert.Null(usage.EligibleRecordedAtUtc);
            var attempt = Assert.Single(usage.Attempts);
            Assert.Equal("NotStarted", attempt.ExecutionEvidence);
            Assert.Null(attempt.ExecutionDuration);
        }

        // Usage audit: running job after start commit is eligible with Unknown evidence and null duration.
        using (var runningUsageResp = await client.GetAsync($"/api/v1/jobs/{running.Job.JobId:D}/usage"))
        {
            Assert.Equal(HttpStatusCode.OK, runningUsageResp.StatusCode);
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(runningUsageResp);
            Assert.True(usage.IsEligible);
            Assert.NotNull(usage.EligibleRecordedAtUtc);
            var attempt = Assert.Single(usage.Attempts);
            Assert.Equal("Unknown", attempt.ExecutionEvidence);
            Assert.Null(attempt.ExecutionDuration);
        }

        // Usage audit: succeeded job preserves Executed evidence and known duration.
        using (var succeededUsageResp = await client.GetAsync($"/api/v1/jobs/{succeeded.Job.JobId:D}/usage"))
        {
            Assert.Equal(HttpStatusCode.OK, succeededUsageResp.StatusCode);
            var usage = await ReadJsonAsync<JobUsageAuditResponse>(succeededUsageResp);
            Assert.True(usage.IsEligible);
            var attempt = Assert.Single(usage.Attempts);
            Assert.Equal("Executed", attempt.ExecutionEvidence);
            Assert.NotNull(attempt.ExecutionDuration);
        }
    }

    [Fact]
    public async Task End_to_end_http_submission_runs_real_worker_and_exposes_committed_result_and_usage()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, ownerId: "e2e-owner", enableWorker: true);
        using var client = factory.CreateClient();

        using var submitResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), "e2e-http-worker-1"));
        Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
        var submitted = await ReadJsonAsync<JobSubmissionResponse>(submitResp);
        Assert.Equal($"/api/v1/jobs/{submitted.JobId:D}", submitResp.Headers.Location?.OriginalString);

        var deadline = DateTime.UtcNow + EndToEndTimeout;
        JobStatusResponse? status = null;
        while (DateTime.UtcNow < deadline)
        {
            using var statusResp = await client.GetAsync($"/api/v1/jobs/{submitted.JobId:D}");
            Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
            status = await ReadJsonAsync<JobStatusResponse>(statusResp);
            if (status.Status == "Succeeded")
            {
                break;
            }

            await Task.Delay(100);
        }

        Assert.NotNull(status);
        Assert.Equal("Succeeded", status!.Status);
        Assert.True(status.HasRetainedPlan);

        using var resultResp = await client.GetAsync($"/api/v1/jobs/{submitted.JobId:D}/result");
        Assert.Equal(HttpStatusCode.OK, resultResp.StatusCode);
        var result = await ReadJsonAsync<JobResultResponse>(resultResp);
        Assert.Equal("Succeeded", result.Status);
        Assert.Equal("Completed", result.TerminationReason);
        Assert.Equal("Completed", result.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmName, result.AlgorithmName);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmVersion, result.AlgorithmVersion);
        Assert.Single(result.Bars);

        using var usageResp = await client.GetAsync($"/api/v1/jobs/{submitted.JobId:D}/usage");
        Assert.Equal(HttpStatusCode.OK, usageResp.StatusCode);
        var usage = await ReadJsonAsync<JobUsageAuditResponse>(usageResp);
        Assert.True(usage.IsEligible);
        Assert.Equal("e2e-owner", usage.OwnerId);
        var attempt = Assert.Single(usage.Attempts);
        Assert.Equal("Executed", attempt.ExecutionEvidence);
        Assert.NotNull(attempt.ExecutionDuration);
    }

    [Fact]
    public async Task Unconfigured_database_returns_503_for_valid_requests_and_400_for_invalid_requests_without_leaking_secrets()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(static builder =>
        {
            builder.ConfigureAppConfiguration(static (_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CuttingOptimizer"] = ""
                });
            });
        });

        using var client = factory.CreateClient();
        var someId = Guid.NewGuid();

        using (var postResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), "unconfigured-1")))
        {
            AssertProblemEnvelope(await ReadProblemAsync(postResp), 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
        }

        foreach (var path in new[]
        {
            "/api/v1/jobs",
            $"/api/v1/jobs/{someId:D}",
            $"/api/v1/jobs/{someId:D}/result",
            $"/api/v1/jobs/{someId:D}/usage"
        })
        {
            using var resp = await client.GetAsync(path);
            AssertProblemEnvelope(await ReadProblemAsync(resp), 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
        }

        // Invalid input still returns deterministic 400 even when persistence is unconfigured.
        using (var invalidPost = await client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), idempotencyKey: null)))
        {
            AssertProblemEnvelope(await ReadProblemAsync(invalidPost), 400, ApiContractConstants.ErrorCodes.MissingIdempotencyKey);
        }

        var freshBarInfeasibleJson = BuildValidSubmitJson(
            stockLength: "100",
            bladeWidth: "3",
            kerfMode: "ActualCut",
            boundaryPolicy: "RequireFullKerf",
            demandJson: """[{ "lineId": "A", "length": "99", "quantity": 1 }]""");
        using (var freshBarResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", freshBarInfeasibleJson, "unconfigured-ta015")))
        {
            var problem = await ReadProblemAsync(freshBarResp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
            Assert.Contains(problem.Errors, static e => e.Field == "demand[0].length" && e.Code == ApiContractConstants.FieldErrorCodes.InfeasibleFreshBar);
        }

        var overCeilingJson = """
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": {
                "stockLength": "100",
                "bladeWidth": "3",
                "kerfAccountingMode": "ActualCut",
                "minReusableRemnant": "10",
                "requestedLimits": { "candidateEvaluations": 99999999, "executionTime": "00:00:10" }
              },
              "demand": [{ "lineId": "A", "length": "48", "quantity": 1 }]
            }
            """;
        using (var overCeilingResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", overCeilingJson, "unconfigured-ceiling")))
        {
            var problem = await ReadProblemAsync(overCeilingResp);
            AssertProblemEnvelope(problem, 400, ApiContractConstants.ErrorCodes.ValidationFailed);
            Assert.Contains(problem.Errors, static e => e.Field == "settings.requestedLimits.candidateEvaluations" && e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        }

        using (var invalidPage = await client.GetAsync("/api/v1/jobs?pageSize=999"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(invalidPage), 400, ApiContractConstants.ErrorCodes.InvalidPageSize);
        }

        // Cancellation route is owned by #24, not #19 (no /cancel route endpoint is mapped).
        var endpoints = factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints;
        Assert.DoesNotContain(
            endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>(),
            static endpoint => endpoint.RoutePattern.RawText?.Contains("cancel", StringComparison.OrdinalIgnoreCase) == true);
        using (var cancelResp = await client.PostAsync($"/api/v1/jobs/{someId:D}/cancel", null))
        {
            Assert.True(cancelResp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        }
    }

    [Fact]
    public async Task Unreachable_database_returns_redacted_503_without_stack_trace_sql_or_connection_string()
    {
        const string sentinelSecret = "SuperSecretDbPassword_12345";
        var unreachableConnStr = $"Host=127.0.0.1;Port=1;Database=missing_db;Username=secret_user;Password={sentinelSecret};Timeout=1;Command Timeout=1";

        await using var factory = CreateWebFactory(unreachableConnStr, enableWorker: false);
        using var client = factory.CreateClient();

        using var postResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", BuildValidSubmitJson(), "down-db-post"));
        var postBody = await postResp.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, postResp.StatusCode);
        Assert.DoesNotContain(sentinelSecret, postBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Npgsql", postBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SELECT ", postBody, StringComparison.OrdinalIgnoreCase);
        var postProblem = JsonSerializer.Deserialize<ApiProblemDetails>(postBody, ApiJsonSerialization.StrictOptions)!;
        AssertProblemEnvelope(postProblem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);

        using var getResp = await client.GetAsync("/api/v1/jobs");
        var getBody = await getResp.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, getResp.StatusCode);
        Assert.DoesNotContain(sentinelSecret, getBody, StringComparison.Ordinal);
        var getProblem = JsonSerializer.Deserialize<ApiProblemDetails>(getBody, ApiJsonSerialization.StrictOptions)!;
        AssertProblemEnvelope(getProblem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
    }

    private static WebApplicationFactory<Program> CreateWebFactory(
        string connectionString,
        string ownerId = "internal-owner",
        bool enableWorker = true,
        IReadOnlyDictionary<string, string?>? limitsOverrides = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            // UseSetting applies before minimal-hosting top-level statements read builder.Configuration.
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["TrustedOwnership:OwnerId"] = ownerId
                };

                if (limitsOverrides is not null)
                {
                    foreach (var pair in limitsOverrides)
                    {
                        settings[pair.Key] = pair.Value;
                    }
                }

                config.AddInMemoryCollection(settings);
            });

            if (!enableWorker)
            {
                builder.ConfigureServices(static services =>
                {
                    var workerDescriptors = services
                        .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                        .ToList();
                    foreach (var descriptor in workerDescriptors)
                    {
                        services.Remove(descriptor);
                    }
                });
            }
        });
    }

    private static HttpRequestMessage CreatePostJson(string path, string json, string? idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (idempotencyKey is not null)
        {
            request.Headers.Add(ApiContractConstants.IdempotencyKeyHeaderName, idempotencyKey);
        }

        return request;
    }

    private static string BuildValidSubmitJson(
        string stockLength = "100",
        string bladeWidth = "3",
        string kerfMode = "ActualCut",
        string? boundaryPolicy = null,
        string demandJson = """[{ "lineId": "A", "length": "48", "quantity": 1 }, { "lineId": "B", "length": "49", "quantity": 1 }]""")
    {
        var boundaryFragment = boundaryPolicy is null ? string.Empty : $""", "actualCutBoundaryPolicy": "{boundaryPolicy}" """;
        return $$"""
            {
              "schemaVersion": 1,
              "unit": "mm",
              "material": "Steel",
              "profile": "Tube",
              "settings": {
                "stockLength": "{{stockLength}}",
                "bladeWidth": "{{bladeWidth}}",
                "kerfAccountingMode": "{{kerfMode}}",
                "minReusableRemnant": "10"{{boundaryFragment}}
              },
              "demand": {{demandJson}}
            }
            """;
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        var deserialized = JsonSerializer.Deserialize<T>(raw, ApiJsonSerialization.StrictOptions);
        Assert.NotNull(deserialized);
        return deserialized!;
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await ReadJsonAsync<ApiProblemDetails>(response);
    }

    private static void AssertProblemEnvelope(ApiProblemDetails problem, int expectedStatus, string expectedErrorCode)
    {
        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(ApiContractConstants.SchemaVersion, problem.SchemaVersion);
        Assert.Equal(expectedErrorCode, problem.ErrorCode);
        Assert.Equal($"{ApiContractConstants.ErrorTypePrefix}{expectedErrorCode}", problem.Type);
    }
}
