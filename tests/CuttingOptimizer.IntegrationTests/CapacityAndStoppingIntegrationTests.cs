using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Infrastructure.Configuration;
using CuttingOptimizer.Infrastructure.Reporting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Persistence;
using CuttingOptimizer.Persistence.Entities;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Workers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using UglyToad.PdfPig;
using Xunit.Abstractions;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class CapacityAndStoppingIntegrationTests
{
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(15);

    private readonly PostgreSqlContainerFixture _fixture;
    private readonly ITestOutputHelper _output;

    public CapacityAndStoppingIntegrationTests(
        PostgreSqlContainerFixture fixture,
        ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task Post_jobs_enforces_exact_one_mib_payload_and_ten_km_length_boundaries()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false);
        using var client = factory.CreateClient();

        // Exact 1 MiB (1,048,576 bytes) accepted.
        var exactOneMiB = CapacityWorkloadFixtures.BuildExactByteLengthJobJson(CapacityWorkloadFixtures.ExactOneMiB);
        Assert.Equal(CapacityWorkloadFixtures.ExactOneMiB, exactOneMiB.Length);
        using (var okResp = await client.SendAsync(CreatePostJsonBytes("/api/v1/jobs", exactOneMiB, "cap-1mib-exact")))
        {
            Assert.Equal(HttpStatusCode.Accepted, okResp.StatusCode);
        }

        // 1 MiB + 1 byte (1,048,577 bytes) rejected with 413 payload_too_large.
        var overOneMiB = CapacityWorkloadFixtures.BuildExactByteLengthJobJson(CapacityWorkloadFixtures.OneByteOverOneMiB);
        Assert.Equal(CapacityWorkloadFixtures.OneByteOverOneMiB, overOneMiB.Length);
        using (var overResp = await client.SendAsync(CreatePostJsonBytes("/api/v1/jobs", overOneMiB, "cap-1mib-over")))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, overResp.StatusCode);
            var problem = await ReadProblemAsync(overResp);
            Assert.Equal(ApiContractConstants.ErrorCodes.PayloadTooLarge, problem.ErrorCode);
        }

        // Exact 10 km stock/piece with partial-kerf overhang accepted.
        var maxTenKmJson = CapacityWorkloadFixtures.BuildJobSubmitJson(
            rowCount: 1,
            quantityPerRow: 1,
            stockLength: "10000000",
            bladeWidth: "3",
            minReusableRemnant: "0",
            actualCutBoundaryPolicy: "AllowPartialKerfAtStockEnd",
            basePieceLength: "9999999");
        using (var tenKmOk = await client.SendAsync(CreatePostJson("/api/v1/jobs", maxTenKmJson, "cap-10km-exact")))
        {
            Assert.Equal(HttpStatusCode.Accepted, tenKmOk.StatusCode);
        }

        // 10 km + 1 internal unit (10000000.000625 mm) rejected with 400 validation_failed.
        var overTenKmJson = CapacityWorkloadFixtures.BuildJobSubmitJson(
            rowCount: 1,
            quantityPerRow: 1,
            stockLength: "10000000.000625",
            bladeWidth: "3",
            minReusableRemnant: "0",
            basePieceLength: "100");
        using (var tenKmOver = await client.SendAsync(CreatePostJson("/api/v1/jobs", overTenKmJson, "cap-10km-over")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tenKmOver.StatusCode);
            var problem = await ReadProblemAsync(tenKmOver);
            Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, problem.ErrorCode);
        }
    }

    [Fact]
    public async Task Post_jobs_enforces_custom_ceiling_overrides_at_exact_and_plus_one()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var overrides = new Dictionary<string, string?>
        {
            ["OptimizationLimits:MaximumDemandRows"] = "5",
            ["OptimizationLimits:MaximumExpandedPieces"] = "12",
            ["OptimizationLimits:MaximumCandidateEvaluations"] = "250",
            ["OptimizationLimits:MaximumExecutionTime"] = "00:00:03"
        };

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false, limitsOverrides: overrides);
        using var client = factory.CreateClient();

        // Exact rows=5, pieces=10 (within 12-piece ceiling), eval=250, time=3s accepted.
        var okJson = CapacityWorkloadFixtures.BuildJobSubmitJson(
            rowCount: 5,
            quantityPerRow: 2,
            requestedEvaluations: 250,
            requestedExecutionTime: "00:00:03");
        using (var okResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", okJson, "cap-override-ok")))
        {
            Assert.Equal(HttpStatusCode.Accepted, okResp.StatusCode);
        }

        // Exact pieces=12 (rows=4 <= 5) accepted.
        var exactPiecesJson = CapacityWorkloadFixtures.BuildJobSubmitJson(rowCount: 4, quantityPerRow: 3);
        using (var exactPiecesResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", exactPiecesJson, "cap-override-pieces-exact")))
        {
            Assert.Equal(HttpStatusCode.Accepted, exactPiecesResp.StatusCode);
        }

        // rows=6 rejected (pieces=6 <= 12).
        var tooManyRows = CapacityWorkloadFixtures.BuildJobSubmitJson(rowCount: 6, quantityPerRow: 1);
        using (var rResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", tooManyRows, "cap-override-rows")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rResp.StatusCode);
            Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, (await ReadProblemAsync(rResp)).ErrorCode);
        }

        // pieces=13 > 12 rejected while staying within the 5-row ceiling (rows=1 <= 5).
        var tooManyPieces = CapacityWorkloadFixtures.BuildJobSubmitJson(rowCount: 1, quantityPerRow: 13);
        using (var pResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", tooManyPieces, "cap-override-pieces")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, pResp.StatusCode);
            Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, (await ReadProblemAsync(pResp)).ErrorCode);
        }

        // eval=251 > 250 rejected.
        var tooManyEvals = CapacityWorkloadFixtures.BuildJobSubmitJson(
            rowCount: 1,
            quantityPerRow: 1,
            requestedEvaluations: 251,
            requestedExecutionTime: "00:00:03");
        using (var eResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", tooManyEvals, "cap-override-evals")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, eResp.StatusCode);
            Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, (await ReadProblemAsync(eResp)).ErrorCode);
        }
    }

    [Fact]
    public async Task Post_preview_enforces_fixed_20_row_32_piece_caps_and_stricter_server_limits()
    {
        await using var defaultFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(static builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", string.Empty);
        });
        using var defaultClient = defaultFactory.CreateClient();

        // Exact 20 rows, 20 expanded pieces accepted (200).
        using (var ok20 = await defaultClient.PostAsync(
            "/api/v1/preview",
            new StringContent(CapacityWorkloadFixtures.BuildPreviewRequestJson(20, 1), Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, ok20.StatusCode);
        }

        // 21 rows rejected (400 limit_exceeded).
        using (var over21 = await defaultClient.PostAsync(
            "/api/v1/preview",
            new StringContent(CapacityWorkloadFixtures.BuildPreviewRequestJson(21, 1), Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, over21.StatusCode);
            var problem = await ReadProblemAsync(over21);
            Assert.Equal(ApiContractConstants.ErrorCodes.ValidationFailed, problem.ErrorCode);
            Assert.Contains(problem.Errors, static e => e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        }

        // Exact 32 expanded pieces (16 * 2) accepted; 33 rejected.
        using (var ok32 = await defaultClient.PostAsync(
            "/api/v1/preview",
            new StringContent(CapacityWorkloadFixtures.BuildPreviewRequestJson(16, 2), Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, ok32.StatusCode);
        }

        using (var over33 = await defaultClient.PostAsync(
            "/api/v1/preview",
            new StringContent(CapacityWorkloadFixtures.BuildPreviewRequestJson(11, 3), Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, over33.StatusCode);
            var problem = await ReadProblemAsync(over33);
            Assert.Contains(problem.Errors, static e => e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        }

        // Stricter ServerLimits caps preview below 20/32.
        await using var strictFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(static builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", string.Empty);
            builder.ConfigureAppConfiguration(static (_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["OptimizationLimits:MaximumDemandRows"] = "4",
                    ["OptimizationLimits:MaximumExpandedPieces"] = "6",
                    ["OptimizationLimits:MaximumCandidateEvaluations"] = "100",
                    ["OptimizationLimits:MaximumExecutionTime"] = "00:00:02"
                });
            });
        });
        using var strictClient = strictFactory.CreateClient();

        using (var strictOk = await strictClient.PostAsync(
            "/api/v1/preview",
            new StringContent(CapacityWorkloadFixtures.BuildPreviewRequestJson(3, 2), Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.OK, strictOk.StatusCode);
        }

        using (var strictOver = await strictClient.PostAsync(
            "/api/v1/preview",
            new StringContent(CapacityWorkloadFixtures.BuildPreviewRequestJson(5, 1), Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, strictOver.StatusCode);
            var problem = await ReadProblemAsync(strictOver);
            Assert.Contains(problem.Errors, static e => e.Code == ApiContractConstants.FieldErrorCodes.LimitExceeded);
        }
    }

    [Fact]
    public void Portable_settings_serializer_enforces_exact_one_mib_and_max_depth_32()
    {
        var serializer = new PortableSettingsJsonSerializer();

        // Exact 1 MiB accepted.
        var exactBytes = CapacityWorkloadFixtures.BuildExactByteLengthPortableSettingsJson(PortableSettingsConstants.MaxFileSizeBytes);
        Assert.Equal(PortableSettingsConstants.MaxFileSizeBytes, exactBytes.Length);
        var okResult = serializer.Import(exactBytes);
        Assert.True(okResult.IsSuccess);

        // 1 MiB + 1 byte rejected with payload_too_large.
        var overBytes = CapacityWorkloadFixtures.BuildExactByteLengthPortableSettingsJson(PortableSettingsConstants.MaxFileSizeBytes + 1);
        Assert.Equal(PortableSettingsConstants.MaxFileSizeBytes + 1, overBytes.Length);
        var overResult = serializer.Import(overBytes);
        Assert.False(overResult.IsSuccess);
        Assert.Contains(overResult.Errors, static e => e.Code == PortableSettingsErrorCodes.PayloadTooLarge);

        // MaxJsonDepth = 32 parses cleanly and fails on the unknown property "extra"; 33 fails as invalid_json (depth exceeded).
        var depth32 = CapacityWorkloadFixtures.BuildNestedJsonAtDepth(PortableSettingsConstants.MaxJsonDepth);
        var res32 = serializer.Import(depth32);
        Assert.False(res32.IsSuccess);
        Assert.Contains(
            res32.Errors,
            static e => e.Code == PortableSettingsErrorCodes.UnknownProperty && string.Equals(e.Field, "extra", StringComparison.Ordinal));

        var depth33 = CapacityWorkloadFixtures.BuildNestedJsonAtDepth(PortableSettingsConstants.MaxJsonDepth + 1);
        var res33 = serializer.Import(depth33);
        Assert.False(res33.IsSuccess);
        Assert.Contains(res33.Errors, static e => e.Code == PortableSettingsErrorCodes.InvalidJson);
    }

    [Fact]
    public async Task Durable_worker_runs_at_most_one_active_solver_and_recovers_bounded_25_per_pass()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        // Enqueue 3 jobs and verify max concurrent active optimizer executions is strictly 1.
        var concurrencySpy = new ConcurrencyTrackingOptimizer(TimeSpan.FromMilliseconds(120));
        var jobIds = new List<Guid>(3);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            for (var i = 0; i < 3; i++)
            {
                var seed = PersistedJobSeedBuilder.CreateQueuedJob(BaseTimeUtc.AddSeconds(i));
                jobIds.Add(seed.Job.JobId);
                await seed.SaveAsync(setupDb);
            }
        }

        using (var host = BuildWorkerHost(db.ConnectionString, concurrencySpy, TimeProvider.System))
        {
            await host.StartAsync();
            foreach (var jobId in jobIds)
            {
                await WaitForTerminalStatusAsync(db, jobId, JobStatus.Succeeded);
            }

            await host.StopAsync();
        }

        Assert.Equal(3, concurrencySpy.TotalInvocations);
        Assert.Equal(1, concurrencySpy.MaxObservedConcurrency);

        // Seed 30 expired claimed jobs (> 25) and verify recovery pass processes exactly DefaultBatchSize (25).
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var expiredAt = DateTime.UtcNow.AddMinutes(-5);
            for (var i = 0; i < 30; i++)
            {
                var seed = PersistedJobSeedBuilder.CreateRunningJob(expiredAt.AddSeconds(-30 + i));
                seed.Job.LeaseExpiresAtUtc = expiredAt.AddSeconds(-1 + (i * 0.01));
                await seed.SaveAsync(setupDb);
            }
        }

        var recoveryPort = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobRecoveryPort(db.DataSource, TimeProvider.System);
        var coordinator = new JobRecoveryCoordinator(recoveryPort, TimeProvider.System);

        var pass1 = await coordinator.RecoverPendingAsync();
        Assert.Equal(JobRecoveryCoordinator.DefaultBatchSize, pass1.CandidatesFound);
        Assert.Equal(JobRecoveryCoordinator.DefaultBatchSize, pass1.RetryScheduledCount);

        var pass2 = await coordinator.RecoverPendingAsync();
        Assert.Equal(5, pass2.CandidatesFound);
        Assert.Equal(5, pass2.RetryScheduledCount);
    }

    [Fact]
    public async Task Cancellation_checkpoint_stops_active_solve_and_commits_cancelled_with_truthful_eligibility()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var optimizer = new BlockingCancellationOptimizer(started);

        Guid jobId;
        await using (var factory = CreateWebFactory(
            db.ConnectionString,
            enableWorker: true,
            configureServices: services =>
            {
                services.RemoveAll<ICuttingOptimizer>();
                services.AddSingleton<ICuttingOptimizer>(optimizer);
            }))
        {
            using var client = factory.CreateClient();
            using var submitResp = await client.SendAsync(CreatePostJson(
                "/api/v1/jobs",
                CapacityWorkloadFixtures.BuildJobSubmitJson(rowCount: 1, quantityPerRow: 1, stockLength: "100", basePieceLength: "48"),
                "cap-cancel-active"));
            Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
            var submitted = await ReadJsonAsync<JobSubmissionResponse>(submitResp);
            jobId = submitted.JobId;

            await started.Task.WaitAsync(WaitTimeout);

            var swCancel = Stopwatch.StartNew();
            using var cancelResp = await client.PostAsync($"/api/v1/jobs/{jobId:D}/cancel", null);
            Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);

            var terminal = await WaitForTerminalStatusAsync(db, jobId, JobStatus.Cancelled);
            swCancel.Stop();

            Assert.Equal(JobTerminationReason.Cancelled, terminal.CommittedTerminationReason);
            Assert.True(terminal.IsUsageEligible);
            _output.WriteLine($"CAPACITY_CANCEL_CHECKPOINT | jobId={jobId:D} | cancelToTerminalMs={swCancel.ElapsedMilliseconds}");
        }
    }

    [Fact]
    public async Task Report_pdf_endpoint_enforces_TA_030_concurrency_gate_and_render_timeout()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        // Concurrency gate test: MaxConcurrentRenders = 1, AcquireWaitTimeout = 150ms.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingRenderer = new BlockingPdfRenderer(entered, release);

        await using (var gateFactory = CreateWebFactory(
            db.ConnectionString,
            enableWorker: false,
            reportOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:MaxConcurrentRenders"] = "1",
                ["ReportRendering:AcquireWaitTimeout"] = "00:00:00.150",
                ["ReportRendering:RenderTimeout"] = "00:00:05"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(blockingRenderer);
            }))
        {
            using var client = gateFactory.CreateClient();
            var firstTask = client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
            await entered.Task.WaitAsync(WaitTimeout);

            using var busyResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, busyResp.StatusCode);
            Assert.Equal(ApiContractConstants.ErrorCodes.ReportRendererBusy, (await ReadProblemAsync(busyResp)).ErrorCode);

            release.SetResult();
            using var firstResp = await firstTask;
            Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);
            Assert.Equal("no-store", Assert.Single(firstResp.Headers.GetValues("Cache-Control")));
        }

        // Render timeout test: RenderTimeout = 150ms.
        var slowRenderer = new SlowTimeoutPdfRenderer();
        await using (var timeoutFactory = CreateWebFactory(
            db.ConnectionString,
            enableWorker: false,
            reportOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:MaxConcurrentRenders"] = "2",
                ["ReportRendering:AcquireWaitTimeout"] = "00:00:02",
                ["ReportRendering:RenderTimeout"] = "00:00:00.150"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(slowRenderer);
            }))
        {
            using var client = timeoutFactory.CreateClient();
            using var timeoutResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
            Assert.Equal(HttpStatusCode.GatewayTimeout, timeoutResp.StatusCode);
            Assert.Equal(ApiContractConstants.ErrorCodes.ReportRenderTimeout, (await ReadProblemAsync(timeoutResp)).ErrorCode);
        }
    }

    [Fact]
    [Trait("Category", "Capacity")]
    public async Task Measure_full_cap_1000_rows_10000_pieces_submission_and_durable_execution()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var payload = CapacityWorkloadFixtures.BuildJobSubmitJson(
            rowCount: 1_000,
            quantityPerRow: 10,
            stockLength: "6000",
            bladeWidth: "3",
            minReusableRemnant: "150",
            basePieceLength: "250");
        var payloadBytes = Encoding.UTF8.GetByteCount(payload);

        var gc0Before = GC.CollectionCount(0);
        var gc1Before = GC.CollectionCount(1);
        var gc2Before = GC.CollectionCount(2);
        var workingSetBefore = Process.GetCurrentProcess().WorkingSet64;

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: true);
        using var client = factory.CreateClient();

        var swSubmit = Stopwatch.StartNew();
        using var submitResp = await client.SendAsync(CreatePostJson("/api/v1/jobs", payload, "cap-full-1000x10"));
        swSubmit.Stop();
        Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
        var submitted = await ReadJsonAsync<JobSubmissionResponse>(submitResp);

        var swSolve = Stopwatch.StartNew();
        var terminal = await WaitForAnyTerminalStatusAsync(db, submitted.JobId, TimeSpan.FromSeconds(45));
        swSolve.Stop();

        using var statusResp = await client.GetAsync($"/api/v1/jobs/{submitted.JobId:D}");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);

        var workingSetAfter = Process.GetCurrentProcess().WorkingSet64;
        var gc0 = GC.CollectionCount(0) - gc0Before;
        var gc1 = GC.CollectionCount(1) - gc1Before;
        var gc2 = GC.CollectionCount(2) - gc2Before;

        Assert.True(terminal.Status is JobStatus.Succeeded or JobStatus.TimedOut or JobStatus.Failed);
        Assert.True(terminal.IsUsageEligible);
        if (terminal.Status == JobStatus.Succeeded)
        {
            Assert.True(terminal.HasRetainedPlan);
            Assert.True(terminal.CommittedTerminationReason is JobTerminationReason.Completed or JobTerminationReason.WorkBudgetExhausted);
        }
        else if (terminal.Status == JobStatus.TimedOut)
        {
            Assert.Equal(JobTerminationReason.TimedOut, terminal.CommittedTerminationReason);
        }
        else
        {
            Assert.False(terminal.HasRetainedPlan);
            if (terminal.FailureReason == JobFailureReason.WorkBudgetExhaustedWithoutPlan)
            {
                Assert.Equal(JobTerminationReason.WorkBudgetExhausted, terminal.CommittedTerminationReason);
            }
            else
            {
                Assert.Equal(JobTerminationReason.Failed, terminal.CommittedTerminationReason);
            }
        }

        if (terminal.HasRetainedPlan)
        {
            using var resultResp = await client.GetAsync($"/api/v1/jobs/{submitted.JobId:D}/result");
            Assert.Equal(HttpStatusCode.OK, resultResp.StatusCode);
            var jobResult = await ReadJsonAsync<JobResultResponse>(resultResp);
            Assert.False(jobResult.OptimalityProven);
            AssertResultMatchesDemandAndMaterialBalance(jobResult, expectedRowCount: 1_000, expectedQtyPerRow: 10, expectedPieceInternalUnits: 250L * 1_600L);
        }

        _output.WriteLine(
            $"CAPACITY_INT_JOB_1000X10 | payloadBytes={payloadBytes} | submitMs={swSubmit.ElapsedMilliseconds} | " +
            $"endToEndMs={swSolve.ElapsedMilliseconds} | status={terminal.Status} | " +
            $"committedReason={terminal.CommittedTerminationReason} | rawReason={terminal.RawSolverTerminationReason} | " +
            $"hasPlan={terminal.HasRetainedPlan} | workingSetBeforeBytes={workingSetBefore} | " +
            $"workingSetAfterBytes={workingSetAfter} | gc0={gc0} | gc1={gc1} | gc2={gc2}");
    }

    [Fact]
    [Trait("Category", "Capacity")]
    public async Task Measure_large_multi_bar_pdf_render_and_http_report_endpoint()
    {
        var committedAtUtc = BaseTimeUtc;
        var jobId = Guid.Parse("34343434-0000-4000-8000-000000000034");
        var reportModel = CapacityWorkloadFixtures.BuildMultiBarReportModel(
            barCount: 50,
            piecesPerBar: 10,
            committedAtUtc,
            jobId);

        var renderer = new SkiaCutSheetPdfRenderer();
        var beforeAlloc = GC.GetTotalAllocatedBytes(precise: true);
        var swRender = Stopwatch.StartNew();
        var document = renderer.Render(reportModel);
        swRender.Stop();
        var renderAlloc = GC.GetTotalAllocatedBytes(precise: true) - beforeAlloc;

        var pdfBytes = document.ToArray();
        Assert.True(pdfBytes.Length > 0);
        Assert.True(pdfBytes.Length <= 26_214_400); // TA-030 DefaultMaxPdfBytes (25 MiB)
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5), StringComparison.Ordinal);

        int pdfPigPages;
        using (var pdf = PdfDocument.Open(pdfBytes))
        {
            pdfPigPages = pdf.NumberOfPages;
            Assert.Equal(document.PageCount, pdfPigPages);
            var firstPageText = pdf.GetPage(1).Text;
            Assert.Contains(jobId.ToString("D"), firstPageText, StringComparison.Ordinal);
        }

        // Also measure end-to-end GET /api/v1/jobs/{id}/report.pdf through PostgreSQL 18
        // for both a small saved job and the persisted 50-bar/500-piece multi-bar job.
        var (largeProblem, largeLimits, largePlan) = CapacityWorkloadFixtures.BuildMultiBarPlan(barCount: 50, piecesPerBar: 10);
        var largeState = OptimizationJobState.CreateAccepted(
            jobId,
            $"idem-cap-large-pdf-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(largeProblem).Value,
            PersistedJobSeedBuilder.DefaultOwner,
            largeProblem,
            largeLimits,
            committedAtUtc.AddSeconds(-3));
        var largeAttemptId = Guid.NewGuid();
        var claimed = largeState.TryClaimAttempt(largeAttemptId, committedAtUtc.AddSeconds(-2));
        Assert.True(claimed.IsSuccess);
        var started = claimed.Value!.TryCommitStart(largeAttemptId, claimed.Value.FenceToken, largePlan.AlgorithmName, largePlan.AlgorithmVersion, committedAtUtc.AddSeconds(-1));
        Assert.True(started.IsSuccess);
        var finalized = started.Value!.FinalizeTerminalOutcome(
            largeAttemptId,
            started.Value.FenceToken,
            SolverTerminationReason.Completed,
            largePlan,
            TimeSpan.FromMilliseconds(50),
            largePlan.AlgorithmName,
            largePlan.AlgorithmVersion,
            explicitFailureReason: null,
            failureDetail: null,
            utcNow: committedAtUtc);
        Assert.True(finalized.IsSuccess);
        var largeSeed = PersistedJobSeedBuilder.FromJobState(finalized.Value!);

        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);
        var smallSeed = PersistedJobSeedBuilder.CreateSucceededJob(committedAtUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await smallSeed.SaveAsync(setupDb);
            await largeSeed.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString, enableWorker: false);
        using var client = factory.CreateClient();

        var swHttpSmall = Stopwatch.StartNew();
        using var httpSmallResp = await client.GetAsync($"/api/v1/jobs/{smallSeed.Job.JobId:D}/report.pdf");
        var httpSmallBytes = await httpSmallResp.Content.ReadAsByteArrayAsync();
        swHttpSmall.Stop();
        Assert.Equal(HttpStatusCode.OK, httpSmallResp.StatusCode);
        Assert.Equal("no-store", Assert.Single(httpSmallResp.Headers.GetValues("Cache-Control")));

        int httpSmallPages;
        using (var httpSmallPdf = PdfDocument.Open(httpSmallBytes))
        {
            httpSmallPages = httpSmallPdf.NumberOfPages;
        }

        var swHttpLarge = Stopwatch.StartNew();
        using var httpLargeResp = await client.GetAsync($"/api/v1/jobs/{largeSeed.Job.JobId:D}/report.pdf");
        var httpLargeBytes = await httpLargeResp.Content.ReadAsByteArrayAsync();
        swHttpLarge.Stop();
        Assert.Equal(HttpStatusCode.OK, httpLargeResp.StatusCode);
        Assert.Equal("no-store", Assert.Single(httpLargeResp.Headers.GetValues("Cache-Control")));
        Assert.True(httpLargeBytes.Length <= 26_214_400); // TA-030 DefaultMaxPdfBytes (25 MiB)
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(httpLargeBytes, 0, 5), StringComparison.Ordinal);

        int httpLargePages;
        using (var httpLargePdf = PdfDocument.Open(httpLargeBytes))
        {
            httpLargePages = httpLargePdf.NumberOfPages;
            Assert.Equal(pdfPigPages, httpLargePages);
            Assert.Contains(jobId.ToString("D"), httpLargePdf.GetPage(1).Text, StringComparison.Ordinal);
        }

        _output.WriteLine(
            $"CAPACITY_PDF_MULTI_BAR | bars=50 | piecesPerBar=10 | totalPieces=500 | " +
            $"renderMs={swRender.ElapsedMilliseconds} | pdfBytes={pdfBytes.Length} | pages={pdfPigPages} | " +
            $"allocatedBytes={renderAlloc} | httpSmallPdfMs={swHttpSmall.ElapsedMilliseconds} | " +
            $"httpSmallPdfBytes={httpSmallBytes.Length} | httpSmallPdfPages={httpSmallPages} | " +
            $"httpLargePdfMs={swHttpLarge.ElapsedMilliseconds} | httpLargePdfBytes={httpLargeBytes.Length} | " +
            $"httpLargePdfPages={httpLargePages}");
    }

    [Fact]
    [Trait("Category", "Capacity")]
    public void Measure_portable_settings_exact_one_mib_import_and_export()
    {
        var serializer = new PortableSettingsJsonSerializer();
        var exactBytes = CapacityWorkloadFixtures.BuildExactByteLengthPortableSettingsJson(PortableSettingsConstants.MaxFileSizeBytes);

        var beforeAlloc = GC.GetTotalAllocatedBytes(precise: true);
        var swImport = Stopwatch.StartNew();
        var imported = serializer.Import(exactBytes);
        swImport.Stop();
        var importAlloc = GC.GetTotalAllocatedBytes(precise: true) - beforeAlloc;

        Assert.True(imported.IsSuccess);

        var swExport = Stopwatch.StartNew();
        var exported = serializer.Export(imported.Value!);
        swExport.Stop();
        Assert.True(exported.IsSuccess);
        Assert.True(exported.Value!.Length > 0);

        _output.WriteLine(
            $"CAPACITY_SETTINGS_1MIB | inputBytes={exactBytes.Length} | importMs={swImport.ElapsedMilliseconds} | " +
            $"importAllocatedBytes={importAlloc} | exportMs={swExport.ElapsedMilliseconds} | exportBytes={exported.Value.Length}");
    }

    private static WebApplicationFactory<Program> CreateWebFactory(
        string connectionString,
        bool enableWorker,
        IReadOnlyDictionary<string, string?>? limitsOverrides = null,
        IReadOnlyDictionary<string, string?>? reportOverrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                if (limitsOverrides is not null)
                {
                    cfg.AddInMemoryCollection(limitsOverrides);
                }

                if (reportOverrides is not null)
                {
                    cfg.AddInMemoryCollection(reportOverrides);
                }
            });
            builder.ConfigureServices(services =>
            {
                if (!enableWorker)
                {
                    var workerDescriptors = services
                        .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                        .ToList();
                    foreach (var descriptor in workerDescriptors)
                    {
                        services.Remove(descriptor);
                    }
                }

                configureServices?.Invoke(services);
            });
        });
    }

    private static IHost BuildWorkerHost(string connectionString, ICuttingOptimizer optimizer, TimeProvider timeProvider)
    {
        return Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddSingleton(timeProvider);
                services.AddCuttingOptimizerPersistence(connectionString);
                services.AddDurableJobWorker();
                services.RemoveAll<ICuttingOptimizer>();
                services.AddSingleton(optimizer);
            })
            .Build();
    }

    private static HttpRequestMessage CreatePostJson(string path, string json, string idempotencyKey)
    {
        return CreatePostJsonBytes(path, Encoding.UTF8.GetBytes(json), idempotencyKey);
    }

    private static HttpRequestMessage CreatePostJsonBytes(string path, byte[] utf8Bytes, string idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(utf8Bytes)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(ApiContractConstants.IdempotencyKeyHeaderName, idempotencyKey);
        return request;
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<T>(json, ApiJsonSerialization.StrictOptions)!;
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize<ApiProblemDetails>(json, ApiJsonSerialization.StrictOptions)!;
    }

    private static async Task<JobStatusSnapshot> WaitForTerminalStatusAsync(
        PostgresTestDatabase db,
        Guid jobId,
        JobStatus expectedStatus)
    {
        var deadline = DateTime.UtcNow.Add(WaitTimeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var query = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobQueryPort(ctx);
            var snapshot = await query.GetStatusAsync(jobId);
            if (snapshot is not null && snapshot.Status == expectedStatus)
            {
                return snapshot;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Job {jobId:D} did not reach status {expectedStatus} within {WaitTimeout}.");
    }

    private static void AssertResultMatchesDemandAndMaterialBalance(
        JobResultResponse result,
        int expectedRowCount,
        int expectedQtyPerRow,
        long expectedPieceInternalUnits)
    {
        var expected = new HashSet<(string LineId, long InstanceIndex, long LengthInternalUnits)>(capacity: expectedRowCount * expectedQtyPerRow);
        for (var r = 0; r < expectedRowCount; r++)
        {
            var lineId = $"R{r:D4}";
            for (long i = 0; i < expectedQtyPerRow; i++)
            {
                Assert.True(expected.Add((lineId, i, expectedPieceInternalUnits)));
            }
        }

        var actual = new HashSet<(string LineId, long InstanceIndex, long LengthInternalUnits)>(capacity: expected.Count);
        foreach (var bar in result.Bars)
        {
            var accounted = bar.StartTrim.InternalUnits
                + bar.EndTrim.InternalUnits
                + bar.PiecesLength.InternalUnits
                + bar.AccountedKerf.InternalUnits
                + bar.RemainingLength.InternalUnits;
            Assert.Equal(bar.StockLength.InternalUnits, accounted);

            foreach (var placement in bar.Placements)
            {
                Assert.True(actual.Add((placement.LineId, placement.InstanceIndex, placement.Length.InternalUnits)));
            }
        }

        Assert.Equal(expected, actual);
    }

    private static async Task<JobStatusSnapshot> WaitForAnyTerminalStatusAsync(
        PostgresTestDatabase db,
        Guid jobId,
        TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var ctx = PersistedJobSeedBuilder.CreateDbContext(db);
            var query = new CuttingOptimizer.Persistence.Jobs.PostgreSqlJobQueryPort(ctx);
            var snapshot = await query.GetStatusAsync(jobId);
            if (snapshot is not null && snapshot.Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled or JobStatus.TimedOut)
            {
                return snapshot;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Job {jobId:D} did not reach any terminal status within {timeout}.");
    }

    private sealed class ConcurrencyTrackingOptimizer : ICuttingOptimizer
    {
        private readonly TimeSpan _workDuration;
        private int _active;
        private int _maxObserved;
        private int _total;

        public ConcurrencyTrackingOptimizer(TimeSpan workDuration)
        {
            _workDuration = workDuration;
        }

        public string AlgorithmName
        {
            get
            {
                return "ConcurrencySpy";
            }
        }

        public string AlgorithmVersion
        {
            get
            {
                return "1.0.0";
            }
        }

        public int MaxObservedConcurrency
        {
            get
            {
                return Volatile.Read(ref _maxObserved);
            }
        }

        public int TotalInvocations
        {
            get
            {
                return Volatile.Read(ref _total);
            }
        }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            var current = Interlocked.Increment(ref _active);
            Interlocked.Increment(ref _total);
            UpdateMax(current);
            try
            {
                Thread.Sleep(_workDuration);
                var seedResult = new DeterministicSeedOptimizer().GenerateSeeds(problem);
                var plan = CuttingPlanValidator.Validate(
                    problem,
                    CuttingPlanCandidate.FromProblem(
                        problem,
                        seedResult.SelectedPlan!.Bars.Select(static b =>
                        {
                            return new CandidateBar(b.Placements.Select(static p =>
                            {
                                return new CandidatePlacement(p.LineId, p.InstanceIndex, p.Length);
                            }).ToArray());
                        }).ToArray(),
                        AlgorithmName,
                        AlgorithmVersion,
                        SolverTerminationReason.Completed)).Value!;

                return new CuttingOptimizationResult(
                    plan,
                    SolverTerminationReason.Completed,
                    AlgorithmName,
                    AlgorithmVersion,
                    evaluationsUsed: 1,
                    workBudget: effectiveLimits.CandidateEvaluations,
                    lastCheckpoint: new SearchCheckpointEvent(SearchCheckpointStage.CandidateValidation, 1),
                    seeds: [],
                    errors: []);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private void UpdateMax(int current)
        {
            int snapshot;
            do
            {
                snapshot = Volatile.Read(ref _maxObserved);
                if (current <= snapshot)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _maxObserved, current, snapshot) != snapshot);
        }
    }

    private sealed class BlockingCancellationOptimizer : ICuttingOptimizer
    {
        private readonly TaskCompletionSource _started;

        public BlockingCancellationOptimizer(TaskCompletionSource started)
        {
            _started = started;
        }

        public string AlgorithmName
        {
            get
            {
                return "CancelCheckpointSpy";
            }
        }

        public string AlgorithmVersion
        {
            get
            {
                return "1.0.0";
            }
        }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            _started.TrySetResult();
            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
            return new CuttingOptimizationResult(
                selectedPlan: null,
                cancellationToken.IsCancellationRequested ? SolverTerminationReason.Cancelled : SolverTerminationReason.TimedOut,
                AlgorithmName,
                AlgorithmVersion,
                evaluationsUsed: 0,
                workBudget: effectiveLimits.CandidateEvaluations,
                lastCheckpoint: null,
                seeds: [],
                errors: []);
        }
    }

    private sealed class BlockingPdfRenderer : ICutSheetPdfRenderer
    {
        private readonly TaskCompletionSource _entered;
        private readonly TaskCompletionSource _release;

        public BlockingPdfRenderer(TaskCompletionSource entered, TaskCompletionSource release)
        {
            _entered = entered;
            _release = release;
        }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            _entered.TrySetResult();
            _release.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            var bytes = Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF\n");
            return new CutSheetPdfDocument(bytes, CutSheetPdfDocument.BuildSuggestedFileName(report.JobId), 1);
        }
    }

    private sealed class SlowTimeoutPdfRenderer : ICutSheetPdfRenderer
    {
        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF\n");
            return new CutSheetPdfDocument(bytes, CutSheetPdfDocument.BuildSuggestedFileName(report.JobId), 1);
        }
    }
}
