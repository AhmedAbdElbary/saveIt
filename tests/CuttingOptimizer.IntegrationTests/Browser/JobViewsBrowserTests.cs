using System.Net;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Web.Workers;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Browser")]
public sealed class JobViewsBrowserTests : IAsyncLifetime
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);

    private readonly PostgreSqlContainerFixture _pgFixture;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public JobViewsBrowserTests(PostgreSqlContainerFixture pgFixture)
    {
        _pgFixture = pgFixture;
    }

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args = ["--no-sandbox", "--disable-dev-shm-usage"]
        });
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
    }

    [Fact]
    public async Task Jobs_list_handles_empty_state_cursor_paging_and_navigation_with_a11y()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);
        await using var host = StartKestrelHost(db.ConnectionString);

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Empty state first.
        await OpenJobsListAsync(page, host.BaseUrl);
        await Assertions.Expect(page.Locator("[data-jobs-empty='true']")).ToBeVisibleAsync();
        await AssertNoAxeViolationsAsync(page, "/jobs (empty)");

        // Seed 30 jobs (> DefaultPageSize 25).
        Guid newestJobId = Guid.Empty;
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            for (var i = 0; i < 30; i++)
            {
                var seed = i == 29
                    ? PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc.AddMinutes(i))
                    : PersistedJobSeedBuilder.CreateQueuedJob(BaseTimeUtc.AddMinutes(i));
                if (i == 29)
                {
                    newestJobId = seed.Job.JobId;
                }

                await seed.SaveAsync(setupDb);
            }
        }

        // Refresh list -> Page 1 shows 25 jobs.
        await page.Locator("[data-jobs-refresh='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-job-row-id]")).ToHaveCountAsync(25);
        await Assertions.Expect(page.Locator("[data-jobs-page-info='true']")).ToContainTextAsync("Page 1");
        await Assertions.Expect(page.Locator("[data-jobs-prev='true']")).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("[data-jobs-next='true']")).ToBeEnabledAsync();

        // Explicit UTC timestamp format present.
        var tableText = await page.Locator("[data-jobs-table='true']").InnerTextAsync();
        Assert.Contains("UTC", tableText, StringComparison.Ordinal);

        await AssertNoAxeViolationsAsync(page, "/jobs (page 1)");

        // Next -> Page 2 shows 5 jobs.
        await page.Locator("[data-jobs-next='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-job-row-id]")).ToHaveCountAsync(5);
        await Assertions.Expect(page.Locator("[data-jobs-page-info='true']")).ToContainTextAsync("Page 2");
        await Assertions.Expect(page.Locator("[data-jobs-prev='true']")).ToBeEnabledAsync();
        await Assertions.Expect(page.Locator("[data-jobs-next='true']")).ToBeDisabledAsync();

        // Previous -> back to Page 1.
        await page.Locator("[data-jobs-prev='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-job-row-id]")).ToHaveCountAsync(25);
        await Assertions.Expect(page.Locator("[data-jobs-page-info='true']")).ToContainTextAsync("Page 1");

        // Link navigates to /jobs/{id}.
        await page.Locator($"[data-job-link='{newestJobId:D}']").ClickAsync();
        await page.Locator("[data-job-detail-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Job_detail_renders_non_terminal_states_and_updates_on_manual_refresh()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var queued = PersistedJobSeedBuilder.CreateQueuedJob(BaseTimeUtc);
        var running = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc.AddMinutes(1));
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(setupDb);
            await running.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Queued job.
        await OpenJobDetailAsync(page, host.BaseUrl, queued.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Queued");
        await Assertions.Expect(page.Locator("[data-non-terminal-banner='true']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (Queued)");

        // Running job.
        await OpenJobDetailAsync(page, host.BaseUrl, running.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Running");
        await Assertions.Expect(page.Locator("[data-non-terminal-banner='true']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());

        // Transition queued job to Running in DB (with valid attempt + eligibility rows) and verify manual "Refresh status" updates UI in place.
        await OpenJobDetailAsync(page, host.BaseUrl, queued.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Queued");

        await using (var updateDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var runningSeed = PersistedJobSeedBuilder.CreateRunningJob(
                BaseTimeUtc,
                jobId: queued.Job.JobId,
                idempotencyKey: queued.Job.IdempotencyKey);
            var queuedEntity = await updateDb.Jobs.FindAsync(queued.Job.JobId);
            Assert.NotNull(queuedEntity);
            queuedEntity.Status = JobStatus.Running;
            queuedEntity.AttemptCount = runningSeed.Job.AttemptCount;
            queuedEntity.ActiveAttemptId = runningSeed.Job.ActiveAttemptId;
            queuedEntity.FenceToken = runningSeed.Job.FenceToken;
            queuedEntity.LeaseExpiresAtUtc = runningSeed.Job.LeaseExpiresAtUtc;
            queuedEntity.InitialStartCommittedAtUtc = runningSeed.Job.InitialStartCommittedAtUtc;
            queuedEntity.AlgorithmName = runningSeed.Job.AlgorithmName;
            queuedEntity.AlgorithmVersion = runningSeed.Job.AlgorithmVersion;
            queuedEntity.UpdatedAtUtc = BaseTimeUtc.AddMinutes(6);
            updateDb.JobAttempts.AddRange(runningSeed.Attempts);
            if (runningSeed.UsageRecord is not null)
            {
                updateDb.JobUsageRecords.Add(runningSeed.UsageRecord);
            }

            await updateDb.SaveChangesAsync();
        }

        await page.Locator("[data-refresh-status='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Running");
        await Assertions.Expect(page.Locator("[data-usage-eligible='true']")).ToBeVisibleAsync();

        // Also confirm manual refresh button reloads status on a Succeeded job with plan.
        var completedSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc.AddMinutes(5));
        await using (var seedDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await completedSeed.SaveAsync(seedDb);
        }

        await OpenJobDetailAsync(page, host.BaseUrl, completedSeed.Job.JobId.ToString("D"));
        await page.Locator("[data-refresh-status='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");
        await Assertions.Expect(page.Locator("[data-optimality-proven='true']")).ToContainTextAsync("Optimality proven: No (heuristic search)");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Job_detail_distinguishes_interrupted_retained_plan_from_succeeded_and_no_plan_terminals()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var cancelledWithPlan = PersistedJobSeedBuilder.CreateCancelledJob(BaseTimeUtc, started: true, retainPlan: true);
        var timedOutWithPlan = PersistedJobSeedBuilder.CreateTimedOutJob(BaseTimeUtc.AddMinutes(1), retainPlan: true);
        var failedNoPlan = PersistedJobSeedBuilder.CreateFailedJob(BaseTimeUtc.AddMinutes(2), JobFailureReason.SolverFailed);
        var cancelledNoPlan = PersistedJobSeedBuilder.CreateCancelledJob(BaseTimeUtc.AddMinutes(3), started: false, retainPlan: false);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await cancelledWithPlan.SaveAsync(setupDb);
            await timedOutWithPlan.SaveAsync(setupDb);
            await failedNoPlan.SaveAsync(setupDb);
            await cancelledNoPlan.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Cancelled with retained plan -> Warning banner, NOT Succeeded, shows result.
        await OpenJobDetailAsync(page, host.BaseUrl, cancelledWithPlan.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true']")).ToContainTextAsync("not a succeeded completed job");
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (Cancelled with retained plan)");

        // TimedOut with retained plan -> Warning banner, shows result.
        await OpenJobDetailAsync(page, host.BaseUrl, timedOutWithPlan.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();

        // Failed without plan -> Error banner, no result section.
        await OpenJobDetailAsync(page, host.BaseUrl, failedNoPlan.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-terminal-no-plan-banner='true'] .cds--inline-notification--error")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-failure-reason='true']")).ToContainTextAsync("SolverFailed");
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (Failed without plan)");

        // Cancelled without plan (unstarted) -> Warning banner, NotStarted usage audit, no result section.
        await OpenJobDetailAsync(page, host.BaseUrl, cancelledNoPlan.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-terminal-no-plan-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-usage-eligible='false']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-usage-eligible-at='true']")).ToContainTextAsync("Not recorded");
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());

        tracker.AssertClean();
    }

    [Fact]
    public async Task Job_detail_renders_usage_audit_unknown_crash_evidence_and_multi_attempt_history()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var limits = PersistedJobSeedBuilder.CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            Guid.NewGuid(),
            $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(problem).Value,
            "owner-audit-1",
            problem,
            limits,
            BaseTimeUtc);

        var attempt1 = Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(attempt1, BaseTimeUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(attempt1, state.FenceToken, "AlgoA", "1.0.0", BaseTimeUtc.AddSeconds(2)));
        state = RequireSuccess(state.ReconcileInfrastructureInterruption(
            attempt1,
            state.FenceToken,
            SolverExecutionEvidence.Unknown,
            executionDuration: null,
            failureDetail: "Worker crashed after start.",
            utcNow: BaseTimeUtc.AddSeconds(5)));

        var attempt2 = Guid.NewGuid();
        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem, "AlgoA", "1.0.0", SolverTerminationReason.Completed);
        state = RequireSuccess(state.TryClaimAttempt(attempt2, BaseTimeUtc.AddSeconds(7)));
        state = RequireSuccess(state.TryCommitStart(attempt2, state.FenceToken, "AlgoA", "1.0.0", BaseTimeUtc.AddSeconds(8)));
        state = RequireSuccess(state.FinalizeTerminalOutcome(
            attempt2,
            state.FenceToken,
            SolverTerminationReason.Completed,
            plan,
            TimeSpan.FromMilliseconds(42.5),
            "AlgoA",
            "1.0.0",
            explicitFailureReason: null,
            failureDetail: null,
            utcNow: BaseTimeUtc.AddSeconds(9)));

        var seed = PersistedJobSeedBuilder.FromJobState(state);
        var unstartedSeed = PersistedJobSeedBuilder.CreateClaimedUnstartedJob(BaseTimeUtc.AddMinutes(2));

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
            await unstartedSeed.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Multi-attempt job: attempt 1 Unknown evidence + Unknown duration, attempt 2 Executed + 42.5 ms.
        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-usage-eligible='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-usage-owner='true']")).ToContainTextAsync("owner-audit-1");

        var attempt1Row = page.Locator("tr[data-attempt-number='1']");
        await Assertions.Expect(attempt1Row).ToHaveAttributeAsync("data-execution-evidence", "Unknown");
        await Assertions.Expect(attempt1Row.Locator("[data-attempt-duration='true']")).ToHaveTextAsync("Unknown");

        var attempt2Row = page.Locator("tr[data-attempt-number='2']");
        await Assertions.Expect(attempt2Row).ToHaveAttributeAsync("data-execution-evidence", "Executed");
        await Assertions.Expect(attempt2Row.Locator("[data-attempt-duration='true']")).ToContainTextAsync("42.5 ms");

        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (multi-attempt usage audit)");

        // Claimed unstarted job: NotStarted evidence + Unknown duration + not eligible.
        await OpenJobDetailAsync(page, host.BaseUrl, unstartedSeed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-usage-eligible='false']")).ToBeVisibleAsync();
        var unstartedRow = page.Locator("tr[data-attempt-number='1']");
        await Assertions.Expect(unstartedRow).ToHaveAttributeAsync("data-execution-evidence", "NotStarted");
        await Assertions.Expect(unstartedRow.Locator("[data-attempt-duration='true']")).ToHaveTextAsync("Unknown");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Job_detail_renders_partial_overhang_exact_fit_remnant_threshold_and_bar_pagination()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        // 1) 100/3/99 partial kerf overhang -> 1 mm kerf, 2 mm overhang.
        var overhangProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            minimumReusableInternalUnits: 16_000,
            pieces: [new RequiredPiece("A1", LengthOperations.FromInternalUnits(158_400, LengthUnit.Millimeter, allowZero: false), 1)]);
        var overhangSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc, problem: overhangProblem);

        // 1b) Trimmed partial kerf overhang: 100 mm stock, 5 mm end trim, 94 mm piece, 3 mm blade -> 1 mm kerf (94-95), 2 mm overhang (95-97).
        var trimmedOverhangProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            endTrimInternalUnits: 8_000,
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            minimumReusableInternalUnits: 16_000,
            pieces: [new RequiredPiece("T1", LengthOperations.FromInternalUnits(150_400, LengthUnit.Millimeter, allowZero: false), 1)]);
        var trimmedOverhangSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc.AddSeconds(30), problem: trimmedOverhangProblem);

        // 2) Exact-fit zero-kerf: [48, 49] on 100 mm bar with 3 mm blade.
        var exactProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            minimumReusableInternalUnits: 16_000,
            pieces:
            [
                new RequiredPiece("Z-second", LengthOperations.FromInternalUnits(78_400, LengthUnit.Millimeter, allowZero: false), 1),
                new RequiredPiece("A-first", LengthOperations.FromInternalUnits(76_800, LengthUnit.Millimeter, allowZero: false), 1)
            ]);
        var exactPlan = BuildSingleBarValidatedPlan(exactProblem, [("A-first", 0, 76_800), ("Z-second", 0, 78_400)]);
        var exactSeed = CreateSucceededJobWithPlan(BaseTimeUtc.AddMinutes(1), exactProblem, exactPlan);

        // 3) Threshold equality: [50, 35] on 100 mm bar with 3 mm blade -> 9 mm remainder == 9 mm min reusable.
        var thresholdProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            minimumReusableInternalUnits: 14_400, // 9 mm
            pieces:
            [
                new RequiredPiece("P1", LengthOperations.FromInternalUnits(80_000, LengthUnit.Millimeter, allowZero: false), 1),
                new RequiredPiece("P2", LengthOperations.FromInternalUnits(56_000, LengthUnit.Millimeter, allowZero: false), 1)
            ]);
        var thresholdPlan = BuildSingleBarValidatedPlan(thresholdProblem, [("P1", 0, 80_000), ("P2", 0, 56_000)]);
        var thresholdSeed = CreateSucceededJobWithPlan(BaseTimeUtc.AddMinutes(2), thresholdProblem, thresholdPlan);

        // 4) Client-side 50 bars/page pagination (55 bars).
        var pagingProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            pieces: [new RequiredPiece("B1", LengthOperations.FromInternalUnits(128_000, LengthUnit.Millimeter, allowZero: false), 55)]);
        var pagingSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc.AddMinutes(3), problem: pagingProblem);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await overhangSeed.SaveAsync(setupDb);
            await trimmedOverhangSeed.SaveAsync(setupDb);
            await exactSeed.SaveAsync(setupDb);
            await thresholdSeed.SaveAsync(setupDb);
            await pagingSeed.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Overhang.
        await OpenJobDetailAsync(page, host.BaseUrl, overhangSeed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-bar-card='true']")).ToHaveAttributeAsync("data-has-overhang", "true");
        await Assertions.Expect(page.Locator("[data-not-to-scale='true']")).ToContainTextAsync("Enlarged detail (not to scale)");
        await Assertions.Expect(page.Locator("[data-total-kerf='true']")).ToContainTextAsync("1 mm");
        await Assertions.Expect(page.Locator("[data-blade-width='true']")).ToContainTextAsync("3 mm");
        await Assertions.Expect(page.Locator("[data-placement-overhang='true']")).ToContainTextAsync("2 mm");
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (100/3/99 overhang)");

        // Trimmed overhang: kerf [94, 95], overhang [95, 97] anchored directly at usable end (no false 5 mm gap).
        await OpenJobDetailAsync(page, host.BaseUrl, trimmedOverhangSeed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-bar-card='true']")).ToHaveAttributeAsync("data-has-overhang", "true");
        await Assertions.Expect(page.Locator("[data-total-kerf='true']")).ToContainTextAsync("1 mm");
        await Assertions.Expect(page.Locator("[data-placement-overhang='true']")).ToContainTextAsync("2 mm");
        var trimmedCoords = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => {
                const kerfRect = document.querySelector(".saveit-svg-segment[data-segment-type='Kerf'] rect");
                const overhangRect = document.querySelector(".saveit-svg-segment[data-segment-type='BladeOverhang'] rect");
                const boundaryLine = document.querySelector("line[data-overhang-boundary='true']");
                const endTrimRect = document.querySelector(".saveit-svg-segment[data-segment-type='EndTrim'] rect");
                return {
                    kerfEnd: parseFloat(kerfRect.getAttribute('x')) + parseFloat(kerfRect.getAttribute('width')),
                    overhangStart: parseFloat(overhangRect.getAttribute('x')),
                    overhangWidth: parseFloat(overhangRect.getAttribute('width')),
                    boundaryX: parseFloat(boundaryLine.getAttribute('x1')),
                    endTrimStart: parseFloat(endTrimRect.getAttribute('x')),
                    endTrimEnd: parseFloat(endTrimRect.getAttribute('x')) + parseFloat(endTrimRect.getAttribute('width'))
                };
            }
            """);
        Assert.Equal(trimmedCoords["kerfEnd"], trimmedCoords["overhangStart"], precision: 2);
        Assert.Equal(trimmedCoords["endTrimStart"], trimmedCoords["overhangStart"], precision: 2);
        Assert.Equal(trimmedCoords["endTrimStart"], trimmedCoords["boundaryX"], precision: 2);
        Assert.True(
            trimmedCoords["overhangStart"] + trimmedCoords["overhangWidth"] < trimmedCoords["endTrimEnd"],
            "Expected 2 mm overhang (95-97 mm) to stay within the 5 mm end trim zone (95-100 mm).");
        await Assertions.Expect(page.Locator("svg.saveit-bar-svg")).ToContainTextAsync("Usable end");
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (100/5/94/3 trimmed overhang)");

        // Exact-fit + ordinal-sorted demand.
        await OpenJobDetailAsync(page, host.BaseUrl, exactSeed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-bar-card='true']")).ToHaveAttributeAsync("data-has-exact-fit", "true");
        await Assertions.Expect(page.Locator("[data-placement-exact-fit='true']")).ToContainTextAsync("Exact fit — 0 extra kerf");
        var demandIds = await page.Locator("[data-demand-line-id]").EvaluateAllAsync<string[]>(
            "els => els.map(e => e.getAttribute('data-demand-line-id'))");
        Assert.Equal(["A-first", "Z-second"], demandIds);

        // Threshold equality (9 mm reusable remnant).
        await OpenJobDetailAsync(page, host.BaseUrl, thresholdSeed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-total-reusable='true']")).ToContainTextAsync("9 mm");
        await Assertions.Expect(page.Locator("[data-total-scrap='true']")).ToContainTextAsync("0 mm");
        Assert.Equal(1, await page.Locator(".saveit-svg-segment[data-segment-type='ReusableRemnant']").CountAsync());

        // 50 bars/page pagination.
        await OpenJobDetailAsync(page, host.BaseUrl, pagingSeed.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-bars-range='true']")).ToContainTextAsync("Bars 1–50 of 55");
        await Assertions.Expect(page.Locator("[data-bar-card='true']")).ToHaveCountAsync(50);
        await page.Locator("[data-bars-pagination='top'] [data-bars-next='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-bars-range='true']")).ToContainTextAsync("Bars 51–55 of 55");
        await Assertions.Expect(page.Locator("[data-bar-card='true']")).ToHaveCountAsync(5);

        tracker.AssertClean();
    }

    [Fact]
    public async Task Historical_settings_remain_immutable_after_editing_settings_page()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var problem = PersistedJobSeedBuilder.CreateSampleProblem(
            unit: LengthUnit.Millimeter,
            stockInternalUnits: 160_000, // 100 mm
            bladeWidthInternalUnits: 4_800, // 3 mm
            minimumReusableInternalUnits: 16_000);
        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc, problem: problem);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Change settings in /settings.
        await page.GotoAsync($"{host.BaseUrl}/settings", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".saveit-settings-root[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await page.Locator("#settings-stock-length").FillAsync("500");
        await page.Locator("#settings-blade-width").FillAsync("1");

        // Navigate to persisted job detail and verify original mm / 100 mm / 3 mm snapshot.
        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));
        var settingsText = await page.Locator("[data-effective-settings='true']").InnerTextAsync();
        Assert.Contains("100 mm", settingsText, StringComparison.Ordinal);
        Assert.Contains("3 mm", settingsText, StringComparison.Ordinal);

        tracker.AssertClean();
    }

    [Fact]
    public async Task Missing_job_invalid_guid_unconfigured_db_and_xss_strings_are_handled_safely()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var xssProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            material: "<script>window.__xss=1</script>Steel",
            profile: "<b>Box</b>-40",
            pieces: [new RequiredPiece("L1", LengthOperations.FromInternalUnits(64_000, LengthUnit.Millimeter, allowZero: false), 1)]);
        var xssSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc, problem: xssProblem);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await xssSeed.SaveAsync(setupDb);
        }

        await using var configuredHost = StartKestrelHost(db.ConnectionString);
        await using var unconfiguredHost = StartKestrelHost(connectionString: null);

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, configuredHost.BaseUrl);

        // Missing job.
        await OpenJobDetailAsync(page, configuredHost.BaseUrl, Guid.NewGuid().ToString("D"));
        await Assertions.Expect(page.Locator("[data-job-not-found='true']")).ToBeVisibleAsync();

        // Invalid GUID.
        await OpenJobDetailAsync(page, configuredHost.BaseUrl, "not-a-valid-guid");
        await Assertions.Expect(page.Locator("[data-invalid-job-id='true']")).ToBeVisibleAsync();

        // XSS encoding check.
        await OpenJobDetailAsync(page, configuredHost.BaseUrl, xssSeed.Job.JobId.ToString("D"));
        var xssTriggered = await page.EvaluateAsync<bool>("() => Boolean(window.__xss)");
        Assert.False(xssTriggered, "Unescaped script execution detected.");
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToContainTextAsync("<script>window.__xss=1</script>Steel");
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToContainTextAsync("<b>Box</b>-40");

        tracker.AssertClean();

        // Unconfigured DB -> 503 Persistence unavailable on both /jobs and /jobs/{id}.
        await using var unconfiguredContext = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var unconfiguredPage = await unconfiguredContext.NewPageAsync();
        var unconfiguredTracker = AttachTracking(unconfiguredPage, unconfiguredHost.BaseUrl);

        await OpenJobsListAsync(unconfiguredPage, unconfiguredHost.BaseUrl);
        await Assertions.Expect(unconfiguredPage.Locator("[data-persistence-unavailable='true']")).ToContainTextAsync("503 Persistence unavailable");

        await OpenJobDetailAsync(unconfiguredPage, unconfiguredHost.BaseUrl, Guid.NewGuid().ToString("D"));
        await Assertions.Expect(unconfiguredPage.Locator("[data-persistence-unavailable='true']")).ToContainTextAsync("503 Persistence unavailable");

        unconfiguredTracker.AssertClean();
    }

    [Fact]
    public async Task Jobs_and_detail_reflow_at_320px_support_keyboard_and_pass_a11y()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 320, Height = 640 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // /jobs at 320px.
        await OpenJobsListAsync(page, host.BaseUrl);
        var listMetrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);
        Assert.True(
            listMetrics["scrollWidth"] <= listMetrics["clientWidth"] + 1,
            $"/jobs overflows horizontally at 320px ({listMetrics["scrollWidth"]:F1} > {listMetrics["clientWidth"]:F1}).");
        await AssertNoAxeViolationsAsync(page, "/jobs (320px)");

        // Keyboard activate job link.
        var jobLink = page.Locator($"[data-job-link='{seed.Job.JobId:D}']");
        await jobLink.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Locator("[data-job-detail-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });

        // /jobs/{id} at 320px.
        var detailMetrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);
        Assert.True(
            detailMetrics["scrollWidth"] <= detailMetrics["clientWidth"] + 1,
            $"/jobs/{{id}} overflows horizontally at 320px ({detailMetrics["scrollWidth"]:F1} > {detailMetrics["clientWidth"]:F1}).");
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (320px)");

        // Keyboard trigger Refresh status button.
        var refreshBtn = page.Locator("[data-refresh-status='true']");
        await refreshBtn.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Job_detail_reloads_when_status_and_usage_snapshots_diverge_mid_read()
    {
        var problem = PersistedJobSeedBuilder.CreateSampleProblem();
        var limits = PersistedJobSeedBuilder.CreateSampleLimits();
        var plan = PersistedJobSeedBuilder.BuildValidatedSamplePlan(problem);
        var jobId = Guid.NewGuid();
        var attemptId = Guid.NewGuid();

        var staleStatus = new JobStatusSnapshot(
            jobId,
            PersistedJobSeedBuilder.DefaultOwner,
            JobStatus.Running,
            PendingInterruption: null,
            CommittedTerminationReason: null,
            RawSolverTerminationReason: null,
            FailureReason: null,
            IsUsageEligible: true,
            AttemptCount: 1,
            HasRetainedPlan: false,
            BaseTimeUtc,
            BaseTimeUtc.AddSeconds(2),
            CompletedAtUtc: null);

        var finalStatus = new JobStatusSnapshot(
            jobId,
            PersistedJobSeedBuilder.DefaultOwner,
            JobStatus.Succeeded,
            PendingInterruption: null,
            CommittedTerminationReason: JobTerminationReason.Completed,
            RawSolverTerminationReason: SolverTerminationReason.Completed,
            FailureReason: null,
            IsUsageEligible: true,
            AttemptCount: 1,
            HasRetainedPlan: true,
            BaseTimeUtc,
            BaseTimeUtc.AddSeconds(3),
            BaseTimeUtc.AddSeconds(3));

        var finalUsage = new JobUsageAudit(
            jobId,
            PersistedJobSeedBuilder.DefaultOwner,
            isUsageEligible: true,
            initialStartCommittedAtUtc: BaseTimeUtc.AddSeconds(2),
            expandedPieceCount: 3,
            effectiveLimits: limits,
            status: JobStatus.Succeeded,
            committedTerminationReason: JobTerminationReason.Completed,
            rawSolverTerminationReason: SolverTerminationReason.Completed,
            failureReason: null,
            algorithmName: plan.AlgorithmName,
            algorithmVersion: plan.AlgorithmVersion,
            createdAtUtc: BaseTimeUtc,
            completedAtUtc: BaseTimeUtc.AddSeconds(3),
            attempts:
            [
                new JobAttemptAudit(
                    attemptId,
                    1,
                    1,
                    AttemptStatus.Succeeded,
                    BaseTimeUtc.AddSeconds(1),
                    BaseTimeUtc.AddSeconds(2),
                    BaseTimeUtc.AddSeconds(3),
                    SolverExecutionEvidence.Executed,
                    TimeSpan.FromMilliseconds(25),
                    SolverTerminationReason.Completed,
                    plan.AlgorithmName,
                    plan.AlgorithmVersion,
                    failureDetail: null)
            ]);

        var finalOutcome = new CommittedJobResultReadOutcome(
            CommittedJobResultAvailability.Available,
            JobStatus.Succeeded,
            JobTerminationReason.Completed,
            failureReason: null,
            new CommittedJobResult(
                jobId,
                JobStatus.Succeeded,
                JobTerminationReason.Completed,
                SolverTerminationReason.Completed,
                limits,
                plan,
                BaseTimeUtc.AddSeconds(3)));

        var port = new StaleFirstReadJobQueryPort(staleStatus, finalStatus, finalUsage, finalOutcome);
        await using var host = StartKestrelHost(
            connectionString: null,
            configureServices: services =>
            {
                services.AddSingleton<IJobQueryPort>(port);
            });

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        await OpenJobDetailAsync(page, host.BaseUrl, jobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-optimality-proven='true']")).ToContainTextAsync("Optimality proven: No (heuristic search)");
        await Assertions.Expect(page.Locator("tr[data-attempt-number='1']")).ToHaveAttributeAsync("data-execution-evidence", "Executed");
        Assert.True(port.StatusReadCount >= 2, $"Expected bounded reload after status/usage mismatch, observed {port.StatusReadCount} status read(s).");

        tracker.AssertClean();
    }

    private static HostedWebInstance StartKestrelHost(
        string? connectionString,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new RealKestrelFactory(connectionString, configureServices);
        var baseUrl = factory.StartAndGetBaseUrl();
        return new HostedWebInstance(factory, baseUrl);
    }

    private static CuttingPlan BuildSingleBarValidatedPlan(
        CuttingProblem problem,
        IReadOnlyList<(string LineId, long InstanceIndex, long InternalLength)> placements)
    {
        var unit = problem.Settings.Unit ?? LengthUnit.Millimeter;
        var candidatePlacements = placements
            .Select(p => new CandidatePlacement(p.LineId, p.InstanceIndex, LengthOperations.FromInternalUnits(p.InternalLength, unit, allowZero: false)))
            .ToArray();

        var candidate = new CuttingPlanCandidate(
            problem.Material,
            problem.Profile,
            problem.Settings,
            [new CandidateBar(candidatePlacements)],
            PersistedJobSeedBuilder.DefaultAlgorithmName,
            PersistedJobSeedBuilder.DefaultAlgorithmVersion,
            SolverTerminationReason.Completed,
            isComplete: true,
            optimalityProven: false);

        var validation = CuttingPlanValidator.Validate(problem, candidate);
        if (!validation.IsSuccess || validation.Value is null)
        {
            var reason = string.Join("; ", validation.Errors.Select(static e => $"{e.Field}: {e.Reason}"));
            throw new InvalidOperationException($"Test single-bar plan validation failed: {reason}");
        }

        return validation.Value;
    }

    private static PersistedJobSeed CreateSucceededJobWithPlan(
        DateTime createdAtUtc,
        CuttingProblem problem,
        CuttingPlan plan)
    {
        var limits = PersistedJobSeedBuilder.CreateSampleLimits();
        var state = OptimizationJobState.CreateAccepted(
            Guid.NewGuid(),
            $"idem-{Guid.NewGuid():N}",
            RequestFingerprintCalculator.Compute(problem).Value,
            PersistedJobSeedBuilder.DefaultOwner,
            problem,
            limits,
            createdAtUtc);

        var attemptId = Guid.NewGuid();
        state = RequireSuccess(state.TryClaimAttempt(attemptId, createdAtUtc.AddSeconds(1)));
        state = RequireSuccess(state.TryCommitStart(attemptId, state.FenceToken, plan.AlgorithmName, plan.AlgorithmVersion, createdAtUtc.AddSeconds(2)));
        state = RequireSuccess(state.FinalizeTerminalOutcome(
            attemptId,
            state.FenceToken,
            SolverTerminationReason.Completed,
            plan,
            TimeSpan.FromMilliseconds(15),
            plan.AlgorithmName,
            plan.AlgorithmVersion,
            explicitFailureReason: null,
            failureDetail: null,
            utcNow: createdAtUtc.AddSeconds(3)));

        return PersistedJobSeedBuilder.FromJobState(state);
    }

    private static OptimizationJobState RequireSuccess(TransitionResult<OptimizationJobState> result)
    {
        if (!result.IsSuccess || result.Value is null)
        {
            throw new InvalidOperationException($"State transition failed ({result.FailureReason}): {result.Message}");
        }

        return result.Value;
    }

    private static async Task OpenJobsListAsync(IPage page, string baseUrl)
    {
        var response = await page.GotoAsync($"{baseUrl}/jobs", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await page.Locator("[data-jobs-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
    }

    private static async Task OpenJobDetailAsync(IPage page, string baseUrl, string jobIdRaw)
    {
        var response = await page.GotoAsync($"{baseUrl}/jobs/{jobIdRaw}", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await page.Locator("[data-job-detail-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
    }

    private static async Task AssertNoAxeViolationsAsync(IPage page, string contextLabel)
    {
        var results = await page.RunAxe(new AxeRunOptions
        {
            RunOnly = new RunOnlyOptions
            {
                Type = "tag",
                Values = [.. Wcag21Tags]
            }
        });

        var details = results.Violations.Select(static violation =>
        {
            var targets = string.Join(", ", violation.Nodes.Select(static node => node.Target.ToString()));
            return $"[{violation.Impact}] {violation.Id}: {violation.Help} (targets: {targets})";
        });

        Assert.True(
            results.Violations.Length == 0,
            $"Accessibility violations on '{contextLabel}':" + Environment.NewLine + string.Join(Environment.NewLine, details));
    }

    private static RequestTracker AttachTracking(IPage page, string allowedOrigin)
    {
        var tracker = new RequestTracker(allowedOrigin);
        page.Request += (_, request) =>
        {
            tracker.RecordRequest(request.Url);
        };
        page.Response += (_, response) =>
        {
            tracker.RecordResponse(response.Url, response.Status);
        };
        page.PageError += (_, error) =>
        {
            tracker.PageErrors.Add(error);
        };
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                tracker.ConsoleErrors.Add($"{message.Text} ({message.Location})");
            }
        };

        return tracker;
    }

    private sealed class HostedWebInstance : IAsyncDisposable
    {
        private readonly RealKestrelFactory _factory;

        public HostedWebInstance(RealKestrelFactory factory, string baseUrl)
        {
            _factory = factory;
            BaseUrl = baseUrl;
        }

        public string BaseUrl { get; }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
        }
    }

    private sealed class RealKestrelFactory : WebApplicationFactory<Program>
    {
        private readonly string? _connectionString;
        private readonly Action<IServiceCollection>? _configureServices;
        private IHost? _kestrelHost;

        public RealKestrelFactory(string? connectionString, Action<IServiceCollection>? configureServices = null)
        {
            _connectionString = connectionString;
            _configureServices = configureServices;
        }

        public string StartAndGetBaseUrl()
        {
            _ = Server;
            if (_kestrelHost is null)
            {
                throw new InvalidOperationException("Kestrel host failed to initialize.");
            }

            var server = _kestrelHost.Services.GetRequiredService<IServer>();
            var address = server.Features.Get<IServerAddressesFeature>()?.Addresses?.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new InvalidOperationException("Failed to resolve bound loopback Kestrel address.");
            }

            return address.TrimEnd('/');
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", _connectionString ?? string.Empty);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CuttingOptimizer"] = _connectionString ?? string.Empty,
                    ["TrustedOwnership:OwnerId"] = PersistedJobSeedBuilder.DefaultOwner
                });
            });
            builder.ConfigureServices(services =>
            {
                var workers = services
                    .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                    .ToList();
                foreach (var worker in workers)
                {
                    services.Remove(worker);
                }

                _configureServices?.Invoke(services);
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var testHost = builder.Build();
            builder.ConfigureWebHost(webHostBuilder =>
            {
                webHostBuilder.UseKestrel(options =>
                {
                    options.Listen(IPAddress.Loopback, 0);
                });
            });

            _kestrelHost = builder.Build();
            _kestrelHost.Start();
            return testHost;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _kestrelHost?.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class StaleFirstReadJobQueryPort : IJobQueryPort
    {
        private readonly JobStatusSnapshot _staleStatus;
        private readonly JobStatusSnapshot _finalStatus;
        private readonly JobUsageAudit _finalUsage;
        private readonly CommittedJobResultReadOutcome _finalOutcome;
        private int _statusReadCount;

        public StaleFirstReadJobQueryPort(
            JobStatusSnapshot staleStatus,
            JobStatusSnapshot finalStatus,
            JobUsageAudit finalUsage,
            CommittedJobResultReadOutcome finalOutcome)
        {
            _staleStatus = staleStatus;
            _finalStatus = finalStatus;
            _finalUsage = finalUsage;
            _finalOutcome = finalOutcome;
        }

        public int StatusReadCount
        {
            get
            {
                return Volatile.Read(ref _statusReadCount);
            }
        }

        public Task<JobIdempotencyLookupResult?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<JobIdempotencyLookupResult?>(null);
        }

        public Task<JobStatusSnapshot?> GetStatusAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _statusReadCount);
            return Task.FromResult<JobStatusSnapshot?>(call == 1 ? _staleStatus : _finalStatus);
        }

        public Task<JobListPage> ListJobsAsync(JobListQuery query, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new JobListPage([], null, false));
        }

        public Task<CommittedJobResultReadOutcome> GetCommittedResultAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_finalOutcome);
        }

        public Task<JobUsageAudit?> GetUsageAuditAsync(Guid jobId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<JobUsageAudit?>(_finalUsage);
        }
    }

    private sealed class RequestTracker
    {
        private readonly Uri _allowedOrigin;

        public RequestTracker(string allowedOrigin)
        {
            _allowedOrigin = new Uri(allowedOrigin);
        }

        public List<string> ExternalRequests { get; } = [];

        public List<string> FailedAssets { get; } = [];

        public List<string> PageErrors { get; } = [];

        public List<string> ConsoleErrors { get; } = [];

        public void RecordRequest(string url)
        {
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var sameOrigin = string.Equals(uri.Scheme, _allowedOrigin.Scheme, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(uri.Host, _allowedOrigin.Host, StringComparison.OrdinalIgnoreCase)
                    && uri.Port == _allowedOrigin.Port;
                if (!sameOrigin)
                {
                    ExternalRequests.Add(url);
                }
            }
        }

        public void RecordResponse(string url, int status)
        {
            if (status >= 400)
            {
                FailedAssets.Add($"{status} {url}");
            }
        }

        public void AssertClean()
        {
            Assert.True(
                ExternalRequests.Count == 0,
                "Unexpected external/CDN requests: " + string.Join("; ", ExternalRequests));
            Assert.True(
                FailedAssets.Count == 0,
                "Failed local asset requests: " + string.Join("; ", FailedAssets));
            Assert.True(
                PageErrors.Count == 0,
                "Uncaught page errors: " + string.Join("; ", PageErrors));
            Assert.True(
                ConsoleErrors.Count == 0,
                "Browser console errors: " + string.Join("; ", ConsoleErrors));
        }
    }
}
