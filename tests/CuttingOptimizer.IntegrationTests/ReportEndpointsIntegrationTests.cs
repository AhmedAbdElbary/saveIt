using System.Net;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Workers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using UglyToad.PdfPig;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class ReportEndpointsIntegrationTests
{
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 27, 0, 30, 0, DateTimeKind.Utc);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private readonly PostgreSqlContainerFixture _fixture;

    public ReportEndpointsIntegrationTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Get_report_pdf_serves_committed_result_with_safe_headers_no_cache_and_zero_optimizer_calls()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        var optimizerSpy = new ThrowingSpyOptimizer();
        await using var factory = CreateWebFactory(
            db.ConnectionString,
            configureServices: services =>
            {
                services.RemoveAll<ICuttingOptimizer>();
                services.AddSingleton<ICuttingOptimizer>(optimizerSpy);
            });
        using var client = factory.CreateClient();

        using var firstResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);
        Assert.Equal(CutSheetPdfDocument.PdfContentType, firstResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            $"attachment; filename=\"cut-sheet-{seed.Job.JobId:D}.pdf\"",
            firstResp.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal("nosniff", Assert.Single(firstResp.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-store", Assert.Single(firstResp.Headers.GetValues("Cache-Control")));

        var bytes = await firstResp.Content.ReadAsByteArrayAsync();
        AssertStartsWithPdfHeader(bytes);

        using (var pdf = PdfDocument.Open(bytes))
        {
            var text = ExtractAllText(pdf);
            Assert.Contains(seed.Job.JobId.ToString("D"), text, StringComparison.Ordinal);
            Assert.Contains("Steel", text, StringComparison.Ordinal);
            Assert.Contains("Box-40x40", text, StringComparison.Ordinal);
            Assert.Contains("Succeeded", text, StringComparison.Ordinal);
            Assert.Contains("Completed", text, StringComparison.Ordinal);
            Assert.Contains("ActualCut", text, StringComparison.Ordinal);
            Assert.Contains("RequireFullKerf", text, StringComparison.Ordinal);
            Assert.Contains("Optimality proven", text, StringComparison.Ordinal);
            Assert.Contains("false", text, StringComparison.Ordinal);
        }

        Assert.Equal(0, optimizerSpy.CallCount);
    }

    [Fact]
    public async Task Get_report_pdf_renders_fresh_on_each_request_without_server_byte_cache()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        var rendererSpy = new CountingFakePdfRenderer();
        await using var factory = CreateWebFactory(
            db.ConnectionString,
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(rendererSpy);
            });
        using var client = factory.CreateClient();

        using var firstResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        using var secondResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");

        Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResp.StatusCode);
        Assert.Equal("no-store", Assert.Single(firstResp.Headers.GetValues("Cache-Control")));
        Assert.Equal("no-store", Assert.Single(secondResp.Headers.GetValues("Cache-Control")));
        Assert.Equal(2, rendererSpy.CallCount);
    }

    [Fact]
    public async Task Get_report_pdf_enforces_400_404_409_and_503_status_contracts()
    {
        // Unconfigured database: 400 invalid_job_id before persistence check, 503 persistence_unavailable for valid UUID.
        await using (var unconfiguredFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(static builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", string.Empty);
        }))
        {
            using var client = unconfiguredFactory.CreateClient();
            using var badIdResp = await client.GetAsync("/api/v1/jobs/not-a-uuid/report.pdf");
            AssertProblemEnvelope(await ReadProblemAsync(badIdResp), 400, ApiContractConstants.ErrorCodes.InvalidJobId);

            using var emptyIdResp = await client.GetAsync($"/api/v1/jobs/{Guid.Empty:D}/report.pdf");
            AssertProblemEnvelope(await ReadProblemAsync(emptyIdResp), 400, ApiContractConstants.ErrorCodes.InvalidJobId);

            using var validIdResp = await client.GetAsync($"/api/v1/jobs/{Guid.NewGuid():D}/report.pdf");
            AssertProblemEnvelope(await ReadProblemAsync(validIdResp), 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
        }

        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var queued = PersistedJobSeedBuilder.CreateQueuedJob(BaseTimeUtc);
        var running = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc.AddSeconds(1));
        var failed = PersistedJobSeedBuilder.CreateFailedJob(BaseTimeUtc.AddSeconds(2));
        var cancelledNoPlan = PersistedJobSeedBuilder.CreateCancelledJob(BaseTimeUtc.AddSeconds(3), started: true, retainPlan: false);
        var timedOutNoPlan = PersistedJobSeedBuilder.CreateTimedOutJob(BaseTimeUtc.AddSeconds(4), retainPlan: false);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(setupDb);
            await running.SaveAsync(setupDb);
            await failed.SaveAsync(setupDb);
            await cancelledNoPlan.SaveAsync(setupDb);
            await timedOutNoPlan.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString);
        using var pgClient = factory.CreateClient();

        using (var notFoundResp = await pgClient.GetAsync($"/api/v1/jobs/{Guid.NewGuid():D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(notFoundResp), 404, ApiContractConstants.ErrorCodes.JobNotFound);
        }

        using (var queuedResp = await pgClient.GetAsync($"/api/v1/jobs/{queued.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(queuedResp), 409, ApiContractConstants.ErrorCodes.JobNotTerminal);
        }

        using (var runningResp = await pgClient.GetAsync($"/api/v1/jobs/{running.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(runningResp), 409, ApiContractConstants.ErrorCodes.JobNotTerminal);
        }

        using (var failedResp = await pgClient.GetAsync($"/api/v1/jobs/{failed.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(failedResp), 404, ApiContractConstants.ErrorCodes.ResultNotAvailable);
        }

        using (var cancelledResp = await pgClient.GetAsync($"/api/v1/jobs/{cancelledNoPlan.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(cancelledResp), 404, ApiContractConstants.ErrorCodes.ResultNotAvailable);
        }

        using (var timedOutResp = await pgClient.GetAsync($"/api/v1/jobs/{timedOutNoPlan.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(timedOutResp), 404, ApiContractConstants.ErrorCodes.ResultNotAvailable);
        }
    }

    [Fact]
    public async Task Historical_settings_and_limits_remain_immutable_after_server_defaults_change()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var historicalProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            unit: LengthUnit.Centimeter,
            material: "Aluminum",
            profile: "Angle-25x25",
            kerfMode: KerfAccountingMode.ActualCut,
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            objective: OptimizationObjective.WasteThenBars,
            stockInternalUnits: 160_000, // 10 cm
            bladeWidthInternalUnits: 4_800, // 0.3 cm
            startTrimInternalUnits: 1_600, // 0.1 cm
            endTrimInternalUnits: 1_600, // 0.1 cm
            minimumReusableInternalUnits: 16_000, // 1 cm
            pieces: [new RequiredPiece("HIST-1", LengthOperations.FromInternalUnits(96_000, LengthUnit.Centimeter, allowZero: false), 1)]);
        var historicalLimits = PersistedJobSeedBuilder.CreateSampleLimits(
            candidateEvaluations: 77_777,
            executionTime: TimeSpan.FromSeconds(7));
        var seed = PersistedJobSeedBuilder.CreateSucceededJob(
            BaseTimeUtc,
            problem: historicalProblem,
            limits: historicalLimits);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        // Restart host with drastically different server ceilings/defaults and trusted owner.
        await using var changedFactory = CreateWebFactory(
            db.ConnectionString,
            configOverrides: new Dictionary<string, string?>
            {
                ["TrustedOwnership:OwnerId"] = "different-owner-after-upgrade",
                ["OptimizationLimits:MaximumDemandRows"] = "1",
                ["OptimizationLimits:MaximumExpandedPieces"] = "1",
                ["OptimizationLimits:MaximumCandidateEvaluations"] = "500",
                ["OptimizationLimits:MaximumExecutionTime"] = "00:00:01"
            });
        using var client = changedFactory.CreateClient();

        using var resp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var bytes = await resp.Content.ReadAsByteArrayAsync();
        AssertStartsWithPdfHeader(bytes);
        using var pdf = PdfDocument.Open(bytes);
        var text = ExtractAllText(pdf);

        Assert.Contains("Aluminum", text, StringComparison.Ordinal);
        Assert.Contains("Angle-25x25", text, StringComparison.Ordinal);
        Assert.Contains("AllowPartialKerfAtStockEnd", text, StringComparison.Ordinal);
        Assert.Contains("WasteThenBars", text, StringComparison.Ordinal);
        Assert.Contains("77,777", text, StringComparison.Ordinal);
        Assert.Contains("00:00:07", text, StringComparison.Ordinal);
        Assert.Contains("HIST-1", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Interrupted_jobs_with_retained_plan_render_interrupted_banner(bool isCancelled)
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = isCancelled
            ? PersistedJobSeedBuilder.CreateCancelledJob(
                BaseTimeUtc,
                started: true,
                retainPlan: true,
                rawSolverTerminationReason: SolverTerminationReason.Completed)
            : PersistedJobSeedBuilder.CreateTimedOutJob(
                BaseTimeUtc,
                retainPlan: true,
                rawSolverTerminationReason: SolverTerminationReason.TimedOut);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        using var resp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("no-store", Assert.Single(resp.Headers.GetValues("Cache-Control")));

        var bytes = await resp.Content.ReadAsByteArrayAsync();
        AssertStartsWithPdfHeader(bytes);
        using var pdf = PdfDocument.Open(bytes);
        var text = ExtractAllText(pdf);

        var expectedStatus = isCancelled ? "Cancelled" : "TimedOut";
        var expectedRaw = isCancelled ? "Completed" : "TimedOut";
        Assert.Contains("INTERRUPTED RESULT", text, StringComparison.Ordinal);
        Assert.Contains($"STATUS: {expectedStatus}", text, StringComparison.Ordinal);
        Assert.Contains(expectedRaw, text, StringComparison.Ordinal);
        Assert.Contains("Optimality proven: false", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Live_cancel_and_report_pdf_race_never_exposes_uncommitted_state_and_renders_cancelled_retained_plan()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var clock = new ControlledTimeProvider(BaseTimeUtc);
        var attemptId = Guid.NewGuid();
        var seed = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc, attemptId: attemptId);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(
            db.ConnectionString,
            configureServices: services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });
        using var client = factory.CreateClient();

        // While running, report.pdf returns 409 job_not_terminal.
        using (var runningPdf = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(runningPdf), 409, ApiContractConstants.ErrorCodes.JobNotTerminal);
        }

        // Send live #24 POST /cancel concurrently with GET /report.pdf.
        clock.Advance(TimeSpan.FromSeconds(1));
        var cancelTask = client.PostAsync($"/api/v1/jobs/{seed.Job.JobId:D}/cancel", null);
        var pdfDuringCancelTask = client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        await Task.WhenAll(cancelTask, pdfDuringCancelTask);

        using (var cancelResp = await cancelTask)
        {
            Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
            var cancelBody = JsonSerializer.Deserialize<JobCancellationResponse>(
                await cancelResp.Content.ReadAsStringAsync(),
                ApiJsonSerialization.StrictOptions)!;
            Assert.Equal("InterruptionRecordedPending", cancelBody.Outcome);
        }

        using (var pdfDuringCancelResp = await pdfDuringCancelTask)
        {
            Assert.Equal(HttpStatusCode.Conflict, pdfDuringCancelResp.StatusCode);
            AssertProblemEnvelope(await ReadProblemAsync(pdfDuringCancelResp), 409, ApiContractConstants.ErrorCodes.JobNotTerminal);
        }

        // Finalize the cancelled attempt with a retained valid plan (raw solver reason Completed, committed reason Cancelled).
        clock.Advance(TimeSpan.FromSeconds(1));
        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(
            PersistedJobSeedBuilder.CreateSampleProblem(),
            solverTerminationReason: SolverTerminationReason.Completed);

        using (var scope = factory.Services.CreateScope())
        {
            var finalizationPort = scope.ServiceProvider.GetRequiredService<IJobFinalizationPort>();
            var finalized = await finalizationPort.FinalizeTerminalOutcomeAsync(new FinalizeJobCommand(
                seed.Job.JobId,
                attemptId,
                seed.Job.FenceToken,
                SolverTerminationReason.Completed,
                plan,
                TimeSpan.FromMilliseconds(250),
                plan.AlgorithmName,
                plan.AlgorithmVersion,
                FailureReason: null,
                FailureDetail: "Cancelled after incumbent produced.",
                clock.GetUtcNow().UtcDateTime));
            Assert.Equal(FinalizationOutcome.Finalized, finalized.Outcome);
        }

        // Now GET /report.pdf serves the committed Cancelled retained plan with the interrupted banner.
        using var finalPdfResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        Assert.Equal(HttpStatusCode.OK, finalPdfResp.StatusCode);
        var bytes = await finalPdfResp.Content.ReadAsByteArrayAsync();
        AssertStartsWithPdfHeader(bytes);
        using var pdf = PdfDocument.Open(bytes);
        var text = ExtractAllText(pdf);
        Assert.Contains("INTERRUPTED RESULT", text, StringComparison.Ordinal);
        Assert.Contains("STATUS: Cancelled", text, StringComparison.Ordinal);
        Assert.Contains("Completed", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uncovered_glyph_u92fc_and_renderer_exception_return_redacted_500_report_rendering_failed()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var cjkProblem = PersistedJobSeedBuilder.CreateSampleProblem(material: "Steel \u92FC");
        var cjkSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc, problem: cjkProblem);
        var normalSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc.AddSeconds(1));

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await cjkSeed.SaveAsync(setupDb);
            await normalSeed.SaveAsync(setupDb);
        }

        // Real SkiaCutSheetPdfRenderer rejects uncovered U+92FC without host-font fallback.
        await using (var realFactory = CreateWebFactory(db.ConnectionString))
        {
            using var client = realFactory.CreateClient();
            using var resp = await client.GetAsync($"/api/v1/jobs/{cjkSeed.Job.JobId:D}/report.pdf");
            var rawBody = await resp.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
            Assert.Equal("application/problem+json", resp.Content.Headers.ContentType?.MediaType);
            Assert.DoesNotContain("U+92FC", rawBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("IBMPlexSans", rawBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BundledFontProvider", rawBody, StringComparison.OrdinalIgnoreCase);
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;
            AssertProblemEnvelope(problem, 500, ApiContractConstants.ErrorCodes.ReportRenderingFailed);
        }

        // CutSheetRenderingException with sentinel secret must remain completely redacted.
        const string sentinelSecret = "SECRET_FONT_PATH_C:/private/keys.pem";
        await using (var failingFactory = CreateWebFactory(
            db.ConnectionString,
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(new FailingPdfRenderer(new CutSheetRenderingException(sentinelSecret)));
            }))
        {
            using var client = failingFactory.CreateClient();
            using var resp = await client.GetAsync($"/api/v1/jobs/{normalSeed.Job.JobId:D}/report.pdf");
            var rawBody = await resp.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
            Assert.DoesNotContain(sentinelSecret, rawBody, StringComparison.Ordinal);
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;
            AssertProblemEnvelope(problem, 500, ApiContractConstants.ErrorCodes.ReportRenderingFailed);
        }
    }

    [Fact]
    public async Task Invalid_and_oversized_pdf_output_return_redacted_500_report_rendering_failed()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        // Invalid header (does not start with %PDF-).
        await using (var badHeaderFactory = CreateWebFactory(
            db.ConnectionString,
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(new StaticBytesPdfRenderer("NOT-A-PDF"u8.ToArray()));
            }))
        {
            using var client = badHeaderFactory.CreateClient();
            using var resp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
            AssertProblemEnvelope(await ReadProblemAsync(resp), 500, ApiContractConstants.ErrorCodes.ReportRenderingFailed);
        }

        // Oversized output exceeding configured MaxPdfBytes.
        await using (var oversizedFactory = CreateWebFactory(
            db.ConnectionString,
            configOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:MaxPdfBytes"] = "8"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(new StaticBytesPdfRenderer("%PDF-1.4\n0123456789"u8.ToArray()));
            }))
        {
            using var client = oversizedFactory.CreateClient();
            using var resp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
            AssertProblemEnvelope(await ReadProblemAsync(resp), 500, ApiContractConstants.ErrorCodes.ReportRenderingFailed);
        }
    }

    [Fact]
    public async Task Render_timeout_returns_504_report_render_timeout_not_503_persistence_unavailable()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var factory = CreateWebFactory(
            db.ConnectionString,
            configOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:RenderTimeout"] = "00:00:00.150"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(new SlowCooperativePdfRenderer(TimeSpan.FromSeconds(5)));
            });
        using var client = factory.CreateClient();

        using var resp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        var problem = await ReadProblemAsync(resp);
        AssertProblemEnvelope(problem, 504, ApiContractConstants.ErrorCodes.ReportRenderTimeout);
    }

    [Fact]
    public async Task Render_timeout_expiring_before_renderer_returns_still_returns_504_report_render_timeout()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        var renderer = new ReturnsValidPdfAfterCancellationRenderer();
        await using var factory = CreateWebFactory(
            db.ConnectionString,
            configOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:RenderTimeout"] = "00:00:00.100"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(renderer);
            });
        using var client = factory.CreateClient();

        using var resp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        Assert.True(renderer.TokenSignaledBeforeReturn);
        AssertProblemEnvelope(await ReadProblemAsync(resp), 504, ApiContractConstants.ErrorCodes.ReportRenderTimeout);
    }

    [Fact]
    public async Task Concurrency_saturation_returns_503_report_renderer_busy_and_recovers_when_slot_releases()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        var renderer = new BarrierPdfRenderer();
        await using var factory = CreateWebFactory(
            db.ConnectionString,
            configOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:MaxConcurrentRenders"] = "1",
                ["ReportRendering:AcquireWaitTimeout"] = "00:00:00.100",
                ["ReportRendering:RenderTimeout"] = "00:00:10"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(renderer);
            });
        using var client = factory.CreateClient();

        var firstTask = client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
        await renderer.Entered.Task.WaitAsync(WaitTimeout);

        using (var busyResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf"))
        {
            AssertProblemEnvelope(await ReadProblemAsync(busyResp), 503, ApiContractConstants.ErrorCodes.ReportRendererBusy);
        }

        renderer.Release.SetResult();
        using (var firstResp = await firstTask.WaitAsync(WaitTimeout))
        {
            Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);
            AssertStartsWithPdfHeader(await firstResp.Content.ReadAsByteArrayAsync());
        }

        // Subsequent request after slot release succeeds cleanly.
        using (var thirdResp = await client.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf"))
        {
            Assert.Equal(HttpStatusCode.OK, thirdResp.StatusCode);
        }
    }

    [Fact]
    public async Task Unreachable_database_returns_redacted_503_persistence_unavailable()
    {
        const string sentinelSecret = "SuperSecretPdfDbPassword_54321";
        var unreachableConnStr = $"Host=127.0.0.1;Port=1;Database=missing_db;Username=secret_user;Password={sentinelSecret};Timeout=1;Command Timeout=1";

        await using var factory = CreateWebFactory(unreachableConnStr);
        using var client = factory.CreateClient();

        using var resp = await client.GetAsync($"/api/v1/jobs/{Guid.NewGuid():D}/report.pdf");
        var rawBody = await resp.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
        Assert.DoesNotContain(sentinelSecret, rawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Npgsql", rawBody, StringComparison.OrdinalIgnoreCase);
        var problem = JsonSerializer.Deserialize<ApiProblemDetails>(rawBody, ApiJsonSerialization.StrictOptions)!;
        AssertProblemEnvelope(problem, 503, ApiContractConstants.ErrorCodes.PersistenceUnavailable);
    }

    [Theory]
    [InlineData("ReportRendering:MaxConcurrentRenders", "0")]
    [InlineData("ReportRendering:AcquireWaitTimeout", "00:00:00")]
    [InlineData("ReportRendering:AcquireWaitTimeout", "30.00:00:00")]
    [InlineData("ReportRendering:RenderTimeout", "-00:00:01")]
    [InlineData("ReportRendering:RenderTimeout", "60.00:00:00")]
    [InlineData("ReportRendering:MaxPdfBytes", "0")]
    [InlineData("ReportRendering:UnknownKey", "123")]
    public void Invalid_report_rendering_configuration_fails_fast_at_host_startup(string key, string value)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", string.Empty);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [key] = value
                });
            });
        });

        Assert.ThrowsAny<Exception>(() =>
        {
            _ = factory.CreateClient();
        });
    }

    private static WebApplicationFactory<Program> CreateWebFactory(
        string connectionString,
        IReadOnlyDictionary<string, string?>? configOverrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["TrustedOwnership:OwnerId"] = PersistedJobSeedBuilder.DefaultOwner
                };

                if (configOverrides is not null)
                {
                    foreach (var pair in configOverrides)
                    {
                        settings[pair.Key] = pair.Value;
                    }
                }

                config.AddInMemoryCollection(settings);
            });

            builder.ConfigureServices(services =>
            {
                var workerDescriptors = services
                    .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                    .ToList();
                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }

                configureServices?.Invoke(services);
            });
        });
    }

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var raw = await response.Content.ReadAsStringAsync();
        var deserialized = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ApiJsonSerialization.StrictOptions);
        Assert.NotNull(deserialized);
        return deserialized!;
    }

    private static void AssertProblemEnvelope(ApiProblemDetails problem, int expectedStatus, string expectedErrorCode)
    {
        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(ApiContractConstants.SchemaVersion, problem.SchemaVersion);
        Assert.Equal(expectedErrorCode, problem.ErrorCode);
        Assert.Equal($"{ApiContractConstants.ErrorTypePrefix}{expectedErrorCode}", problem.Type);
    }

    private static void AssertStartsWithPdfHeader(byte[] bytes)
    {
        Assert.True(bytes.Length >= 5, "PDF response must contain at least 5 bytes.");
        var prefix = Encoding.ASCII.GetString(bytes, 0, 5);
        Assert.Equal("%PDF-", prefix);
    }

    private static string ExtractAllText(PdfDocument pdf)
    {
        var builder = new StringBuilder();
        for (var i = 1; i <= pdf.NumberOfPages; i++)
        {
            builder.AppendLine(pdf.GetPage(i).Text);
        }

        return builder.ToString();
    }

    private sealed class ThrowingSpyOptimizer : ICuttingOptimizer
    {
        public string AlgorithmName
        {
            get { return "ThrowingSpy"; }
        }

        public string AlgorithmVersion
        {
            get { return "1.0.0"; }
        }

        public int CallCount { get; private set; }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            throw new InvalidOperationException("PDF endpoint must never invoke ICuttingOptimizer.");
        }
    }

    private sealed class CountingFakePdfRenderer : ICutSheetPdfRenderer
    {
        private int _callCount;

        public int CallCount
        {
            get { return Volatile.Read(ref _callCount); }
        }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }

    private sealed class FailingPdfRenderer : ICutSheetPdfRenderer
    {
        private readonly Exception _exception;

        public FailingPdfRenderer(Exception exception)
        {
            _exception = exception;
        }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            throw _exception;
        }
    }

    private sealed class StaticBytesPdfRenderer : ICutSheetPdfRenderer
    {
        private readonly byte[] _bytes;

        public StaticBytesPdfRenderer(byte[] bytes)
        {
            _bytes = bytes;
        }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            return new CutSheetPdfDocument(
                _bytes,
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }

    private sealed class SlowCooperativePdfRenderer : ICutSheetPdfRenderer
    {
        private readonly TimeSpan _delay;

        public SlowCooperativePdfRenderer(TimeSpan delay)
        {
            _delay = delay;
        }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            Task.Delay(_delay, cancellationToken).GetAwaiter().GetResult();
            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }

    private sealed class ReturnsValidPdfAfterCancellationRenderer : ICutSheetPdfRenderer
    {
        public bool TokenSignaledBeforeReturn { get; private set; }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            TokenSignaledBeforeReturn = cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }

    private sealed class BarrierPdfRenderer : ICutSheetPdfRenderer
    {
        private int _hitCount;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _hitCount) == 1)
            {
                Entered.TrySetResult();
                Release.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            }

            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }
}
