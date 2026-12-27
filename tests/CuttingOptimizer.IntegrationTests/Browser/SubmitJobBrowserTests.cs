using System.Net;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Web.Http;
using CuttingOptimizer.Web.Workers;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Browser")]
public sealed class SubmitJobBrowserTests : IAsyncLifetime
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 27, 14, 0, 0, DateTimeKind.Utc);

    private readonly PostgreSqlContainerFixture _pgFixture;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public SubmitJobBrowserTests(PostgreSqlContainerFixture pgFixture)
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
    public async Task Invalid_demand_and_fresh_bar_fit_show_field_errors_and_create_zero_db_rows()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);
        await using var host = StartKestrelHost(db.ConnectionString, enableWorker: false);

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        await OpenSubmitJobPageAsync(page, host.BaseUrl);

        // No client-supplied ownerId input anywhere in DOM.
        Assert.Equal(0, await page.Locator("input[name*='owner' i], input[id*='owner' i]").CountAsync());
        await AssertNoBrowserStorageAsync(page);

        // Fresh-bar infeasibility: stock 100 mm, blade 3 mm, ActualCut + RequireFullKerf, piece 99 mm -> 99 + 3 = 102 > 100.
        await FillValidSettingsAsync(page, unit: "mm", stockLength: "100", bladeWidth: "3", minReusableRemnant: "0");
        await page.Locator("#demand-material").FillAsync("Steel");
        await page.Locator("#demand-profile").FillAsync("Flat 40x5");
        await page.Locator("#demand-unit").SelectOptionAsync("mm");
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        await page.Locator("[name='demand[0].lineId']").FillAsync("P1");
        await page.Locator("[name='demand[0].length']").FillAsync("99");
        await page.Locator("[name='demand[0].quantity']").FillAsync("1");

        await page.Locator("[data-submit-job='true']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-submit-validation-error='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-job-control-panel='true']"))
            .ToHaveAttributeAsync("data-submission-phase", "ValidationRejected");

        var lengthInput = page.Locator("[name='demand[0].length']");
        await Assertions.Expect(lengthInput).ToHaveAttributeAsync("aria-invalid", "true");
        var describedBy = await lengthInput.GetAttributeAsync("aria-describedby");
        Assert.False(string.IsNullOrWhiteSpace(describedBy));

        var errorElementId = describedBy!.Split(' ', StringSplitOptions.RemoveEmptyEntries).First();
        var errorText = await page.Locator($"#{errorElementId}").InnerTextAsync();
        Assert.Contains("kerf", errorText, StringComparison.OrdinalIgnoreCase);

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            Assert.Equal(0, await checkDb.Jobs.CountAsync());
        }

        await AssertNoAxeViolationsAsync(page, "/jobs/new (validation rejected)");
        await AssertNoBrowserStorageAsync(page);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Valid_submit_accepts_durably_polls_to_succeeded_and_links_to_job_detail()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);
        await using var host = StartKestrelHost(db.ConnectionString, enableWorker: true);

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        await OpenSubmitJobPageAsync(page, host.BaseUrl);

        // Settings in mm, demand in cm (independent units with lossless conversion).
        await FillValidSettingsAsync(page, unit: "mm", stockLength: "1000", bladeWidth: "3", minReusableRemnant: "50");
        await page.Locator("#demand-material").FillAsync("Aluminum");
        await page.Locator("#demand-profile").FillAsync("Tube 20x20");
        await page.Locator("#demand-unit").SelectOptionAsync("cm");
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        await page.Locator("[name='demand[0].lineId']").FillAsync("A1");
        await page.Locator("[name='demand[0].length']").FillAsync("25");
        await page.Locator("[name='demand[0].quantity']").FillAsync("3");

        await page.Locator("[data-submit-job='true']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        var panel = page.Locator("[data-job-control-panel='true']");
        var jobIdText = await panel.GetAttributeAsync("data-job-id");
        var idempotencyKey = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.True(Guid.TryParseExact(jobIdText, "D", out var jobId));
        Assert.False(string.IsNullOrWhiteSpace(idempotencyKey));

        // Polling automatically converges to Succeeded once DurableJobWorker completes.
        await Assertions.Expect(page.Locator("[data-active-job-status='Succeeded']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 15_000 });

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var jobs = await checkDb.Jobs.ToListAsync();
            Assert.Single(jobs);
            Assert.Equal(jobId, jobs[0].JobId);
            Assert.Equal(idempotencyKey, jobs[0].IdempotencyKey);
            Assert.Equal(JobStatus.Succeeded, jobs[0].Status);
        }

        await AssertNoAxeViolationsAsync(page, "/jobs/new (accepted and succeeded)");

        // Follow link to saved job detail page.
        await page.Locator("[data-view-saved-job='true']").ClickAsync();
        await page.Locator("[data-job-detail-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5_000
        });
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();

        await AssertNoBrowserStorageAsync(page);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Uncertain_submit_retains_key_locks_inputs_retries_safely_and_abandon_rotates_key()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var faultState = new SubmitFaultState();
        faultState.Mode = SubmitFaultMode.ThrowBeforePersistOnce;

        await using var host = StartKestrelHost(
            db.ConnectionString,
            enableWorker: false,
            configureServices: services =>
            {
                DecorateJobSubmissionPort(services, inner =>
                {
                    return new FaultInjectingJobSubmissionPort(inner, faultState);
                });
            });

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        await OpenSubmitJobPageAsync(page, host.BaseUrl);
        await FillMinimalValidFormAsync(page);

        // 1) First submit fails with 503 BEFORE persisting -> Uncertain, inputs locked, key retained.
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-uncertain='true']")).ToBeVisibleAsync();

        var panel = page.Locator("[data-job-control-panel='true']");
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submission-phase", "SubmissionOutcomeUncertain");
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submit-status-code", "503");

        var key1 = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.False(string.IsNullOrWhiteSpace(key1));
        await Assertions.Expect(page.Locator("#settings-stock-length")).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("#demand-material")).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("[name='demand[0].length']")).ToBeDisabledAsync();

        await AssertNoAxeViolationsAsync(page, "/jobs/new (uncertain 503)");

        // 2) Abandon uncertain attempt rotates key and unlocks inputs.
        await page.Locator("[data-abandon-uncertain='true']").ClickAsync();
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submission-phase", "Idle");
        var key2 = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.False(string.IsNullOrWhiteSpace(key2));
        Assert.NotEqual(key1, key2);
        await Assertions.Expect(page.Locator("#settings-stock-length")).ToBeEnabledAsync();
        await Assertions.Expect(page.Locator("#demand-material")).ToBeEnabledAsync();

        // 3) Next submit PERSISTS in PG 18 then throws 503 -> Uncertain, same key retained.
        faultState.Mode = SubmitFaultMode.PersistThenThrowOnce;
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-uncertain='true']")).ToBeVisibleAsync();
        var key3 = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.Equal(key2, key3);

        // 4) Retry same key -> idempotent replay, ZERO duplicate DB jobs!
        await page.Locator("[data-retry-same-key='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync();
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-idempotency-key", key3!);
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-is-replay", "true");
        await Assertions.Expect(page.Locator("[data-replay-notice='true']")).ToBeVisibleAsync();

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var jobs = await checkDb.Jobs.ToListAsync();
            Assert.Single(jobs);
            Assert.Equal(key3, jobs[0].IdempotencyKey);
        }

        await AssertNoBrowserStorageAsync(page);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Queued_settings_event_during_uncertain_submit_does_not_cause_409_on_retry_same_key()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var faultState = new SubmitFaultState
        {
            Mode = SubmitFaultMode.PersistWaitAndThrowOnce
        };

        await using var host = StartKestrelHost(
            db.ConnectionString,
            enableWorker: false,
            configureServices: services =>
            {
                DecorateJobSubmissionPort(services, inner =>
                {
                    return new FaultInjectingJobSubmissionPort(inner, faultState);
                });
            });

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        await OpenSubmitJobPageAsync(page, host.BaseUrl);
        await FillMinimalValidFormAsync(page);

        // Start submission; server persists the original job (1000 mm stock) and pauses before throwing 503.
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await faultState.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Simulate a queued browser input event mutating settings BEFORE the disabled fieldset lands.
        await page.EvaluateAsync("""
            () => {
                const input = document.getElementById('settings-stock-length');
                if (input) {
                    input.disabled = false;
                    input.value = '2000';
                    input.dispatchEvent(new Event('input', { bubbles: true }));
                }
            }
            """);

        // Give Blazor Server a brief beat to process the queued settings event, then drop the response (503).
        await Task.Delay(250);
        faultState.Release.TrySetResult();

        var panel = page.Locator("[data-job-control-panel='true']");
        await Assertions.Expect(page.Locator("[data-submit-uncertain='true']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submission-phase", "SubmissionOutcomeUncertain");
        var originalKey = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.False(string.IsNullOrWhiteSpace(originalKey));

        // Retry same key MUST replay the original immutable payload (1000 mm) and recover as 202 replay, NOT 409 conflict.
        await page.Locator("[data-retry-same-key='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-idempotency-key", originalKey!);
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-is-replay", "true");
        await Assertions.Expect(page.Locator("[data-replay-notice='true']")).ToBeVisibleAsync();

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var jobs = await checkDb.Jobs.ToListAsync();
            Assert.Single(jobs);
            Assert.Equal(originalKey, jobs[0].IdempotencyKey);
        }

        tracker.AssertClean();
    }

    [Fact]
    public async Task Idempotency_conflict_409_locks_inputs_and_requires_new_submission_to_rotate_key()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var faultState = new SubmitFaultState();
        faultState.Mode = SubmitFaultMode.SeedConflictingPayloadOnce;

        await using var host = StartKestrelHost(
            db.ConnectionString,
            enableWorker: false,
            configureServices: services =>
            {
                DecorateJobSubmissionPort(services, inner =>
                {
                    return new FaultInjectingJobSubmissionPort(inner, faultState);
                });
            });

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        await OpenSubmitJobPageAsync(page, host.BaseUrl);
        await FillMinimalValidFormAsync(page);

        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-conflict='true']")).ToBeVisibleAsync();

        var panel = page.Locator("[data-job-control-panel='true']");
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submission-phase", "Conflict");
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submit-status-code", "409");
        var key1 = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.False(string.IsNullOrWhiteSpace(key1));
        await Assertions.Expect(page.Locator("#demand-material")).ToBeDisabledAsync();

        await AssertNoAxeViolationsAsync(page, "/jobs/new (409 conflict)");

        // Start new submission rotates key and unlocks inputs.
        await page.Locator("[data-new-submission='true']").ClickAsync();
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submission-phase", "Idle");
        var key2 = await panel.GetAttributeAsync("data-idempotency-key");
        Assert.False(string.IsNullOrWhiteSpace(key2));
        Assert.NotEqual(key1, key2);
        await Assertions.Expect(page.Locator("#demand-material")).ToBeEnabledAsync();

        tracker.AssertClean();
    }

    [Fact]
    public async Task Live_cancellation_and_manual_refresh_distinguish_pending_from_committed_terminal()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);
        await using var host = StartKestrelHost(db.ConnectionString, enableWorker: false);

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Job 1: running leased job -> Cancel records PendingCancellation -> worker commits Succeeded -> NOT overwritten!
        await OpenSubmitJobPageAsync(page, host.BaseUrl);
        await FillMinimalValidFormAsync(page);
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync();

        var panel = page.Locator("[data-job-control-panel='true']");
        var job1Id = Guid.ParseExact((await panel.GetAttributeAsync("data-job-id"))!, "D");

        await using (var updateDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var runningSeed = PersistedJobSeedBuilder.CreateRunningJob(BaseTimeUtc, jobId: job1Id);
            var entity = await updateDb.Jobs.FindAsync(job1Id);
            Assert.NotNull(entity);
            entity.Status = JobStatus.Running;
            entity.AttemptCount = runningSeed.Job.AttemptCount;
            entity.ActiveAttemptId = runningSeed.Job.ActiveAttemptId;
            entity.FenceToken = runningSeed.Job.FenceToken;
            entity.LeaseExpiresAtUtc = DateTime.UtcNow.AddMinutes(5);
            entity.InitialStartCommittedAtUtc = runningSeed.Job.InitialStartCommittedAtUtc;
            entity.AlgorithmName = runningSeed.Job.AlgorithmName;
            entity.AlgorithmVersion = runningSeed.Job.AlgorithmVersion;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            updateDb.JobAttempts.AddRange(runningSeed.Attempts);
            if (runningSeed.UsageRecord is not null)
            {
                updateDb.JobUsageRecords.Add(runningSeed.UsageRecord);
            }

            await updateDb.SaveChangesAsync();
        }

        await page.Locator("[data-refresh-status='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-active-job-status='Running']")).ToBeVisibleAsync();

        await page.Locator("[data-cancel-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-cancel-state='pending-cancellation']")).ToBeVisibleAsync();
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-cancellation-state", "PendingCancellation");
        await Assertions.Expect(page.Locator("[data-active-job-status='Running']")).ToBeVisibleAsync();
        await AssertNoAxeViolationsAsync(page, "/jobs/new (pending cancellation)");

        // Simulate worker committing Succeeded before honoring cancellation.
        await using (var updateDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            var entity = await updateDb.Jobs.FindAsync(job1Id);
            Assert.NotNull(entity);
            entity.Status = JobStatus.Succeeded;
            entity.CommittedTerminationReason = JobTerminationReason.Completed;
            entity.RawSolverTerminationReason = SolverTerminationReason.Completed;
            entity.ActiveAttemptId = null;
            entity.LeaseExpiresAtUtc = null;
            entity.CompletedAtUtc = DateTime.UtcNow;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            await updateDb.SaveChangesAsync();
        }

        await page.Locator("[data-refresh-status='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-cancel-state='committed-terminal-other']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-active-job-status='Succeeded']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-cancel-job='true']").CountAsync());

        // Job 2: queued unleased job -> Cancel finalizes immediately to Cancelled.
        await page.Locator("[data-new-submission='true']").ClickAsync();
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync();
        await page.Locator("[data-cancel-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-cancel-state='committed-cancelled']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-active-job-status='Cancelled']")).ToBeVisibleAsync();

        tracker.AssertClean();
    }

    [Fact]
    public async Task Late_cancel_response_from_previous_job_does_not_leak_pending_timeout_onto_new_job()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var cancelGate = new GatedCancelState();
        await using var host = StartKestrelHost(
            db.ConnectionString,
            enableWorker: false,
            configureServices: services =>
            {
                DecorateJobCancellationPort(services, inner =>
                {
                    return new GatedJobCancellationPort(inner, cancelGate);
                });
            });

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Submit Job 1 and start a cancellation request that blocks on cancelGate.
        await OpenSubmitJobPageAsync(page, host.BaseUrl);
        await FillMinimalValidFormAsync(page);
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync();

        var panel = page.Locator("[data-job-control-panel='true']");
        var job1Id = Guid.ParseExact((await panel.GetAttributeAsync("data-job-id"))!, "D");
        cancelGate.ArmForJob(job1Id);

        await page.Locator("[data-cancel-job='true']").ClickAsync();
        await cancelGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // While Job 1's cancellation is in flight, start a new submission and submit Job 2.
        await page.Locator("[data-new-submission='true']").ClickAsync();
        await Assertions.Expect(panel).ToHaveAttributeAsync("data-submission-phase", "Idle");
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']")).ToBeVisibleAsync();
        var job2Id = Guid.ParseExact((await panel.GetAttributeAsync("data-job-id"))!, "D");
        Assert.NotEqual(job1Id, job2Id);

        // Release Job 1's delayed response carrying a pending timeout interruption.
        cancelGate.ReleaseWithPendingTimeout(job1Id);
        await page.Locator("[data-refresh-status='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-active-job-status='Queued']")).ToBeVisibleAsync();

        // Job 2 must NOT inherit Job 1's pending-timeout banner and its Cancel button must remain usable.
        Assert.Equal(0, await page.Locator("[data-cancel-state='pending-timeout']").CountAsync());
        await Assertions.Expect(page.Locator("[data-cancel-job='true']")).ToBeEnabledAsync();
        await page.Locator("[data-cancel-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-cancel-state='committed-cancelled']")).ToBeVisibleAsync();

        tracker.AssertClean();
    }

    [Fact]
    public async Task Keyboard_navigation_320px_reflow_and_a11y_pass_on_submit_job_page()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);
        await using var host = StartKestrelHost(db.ConnectionString, enableWorker: false);

        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl);

        // Header menu links to /jobs/new.
        await page.GotoAsync($"{host.BaseUrl}/jobs", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        var navLink = page.Locator("header a[href='/jobs/new']");
        await Assertions.Expect(navLink).ToBeVisibleAsync();
        await navLink.ClickAsync();
        await page.Locator("[data-submit-job-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5_000
        });

        // Keyboard focus can reach settings, demand, and submit controls via Tab.
        await page.Locator("#settings-unit").FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        var focusedAfterTab = await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''");
        Assert.Equal("settings-stock-length", focusedAfterTab);

        // Removing a demand row restores focus to the neighboring row's Remove button, then Add row when empty.
        await page.Locator("#demand-add-row").ClickAsync();
        await page.Locator("#demand-add-row").ClickAsync();
        await Assertions.Expect(page.Locator("[data-demand-row-index]")).ToHaveCountAsync(2);
        var secondRowRemoveId = await page.Locator("[data-remove-demand-row='1']").GetAttributeAsync("id");
        Assert.False(string.IsNullOrWhiteSpace(secondRowRemoveId));
        await page.Locator("[data-remove-demand-row='0']").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("[data-demand-row-index]")).ToHaveCountAsync(1);
        await page.WaitForFunctionAsync(
            "expectedId => document.activeElement?.id === expectedId",
            secondRowRemoveId,
            new PageWaitForFunctionOptions { Timeout = 5_000 });
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("[data-demand-row-index]")).ToHaveCountAsync(0);
        await page.WaitForFunctionAsync(
            "() => document.activeElement?.id === 'demand-add-row'",
            null,
            new PageWaitForFunctionOptions { Timeout = 5_000 });

        await AssertNoAxeViolationsAsync(page, "/jobs/new (1280x900)");

        // 320px reflow check with zero horizontal overflow.
        await page.SetViewportSizeAsync(320, 640);
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        var overflow = await page.EvaluateAsync<bool>(
            "() => document.documentElement.scrollWidth > window.innerWidth + 1");
        Assert.False(overflow, "Expected no horizontal page overflow at 320px viewport width.");

        await AssertNoAxeViolationsAsync(page, "/jobs/new (320x640)");
        await AssertNoBrowserStorageAsync(page);
        tracker.AssertClean();
    }

    private static HostedWebInstance StartKestrelHost(
        string connectionString,
        bool enableWorker,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new RealKestrelFactory(connectionString, enableWorker, configureServices);
        var baseUrl = factory.StartAndGetBaseUrl();
        return new HostedWebInstance(factory, baseUrl);
    }

    private static void DecorateJobSubmissionPort(
        IServiceCollection services,
        Func<IJobSubmissionPort, IJobSubmissionPort> decorator)
    {
        var descriptors = services.Where(static d => d.ServiceType == typeof(IJobSubmissionPort)).ToList();
        foreach (var descriptor in descriptors)
        {
            services.Remove(descriptor);
            services.Add(ServiceDescriptor.Describe(
                typeof(IJobSubmissionPort),
                provider =>
                {
                    IJobSubmissionPort inner;
                    if (descriptor.ImplementationInstance is IJobSubmissionPort instance)
                    {
                        inner = instance;
                    }
                    else if (descriptor.ImplementationFactory is not null)
                    {
                        inner = (IJobSubmissionPort)descriptor.ImplementationFactory(provider);
                    }
                    else
                    {
                        inner = (IJobSubmissionPort)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
                    }

                    return decorator(inner);
                },
                descriptor.Lifetime));
        }
    }

    private static void DecorateJobCancellationPort(
        IServiceCollection services,
        Func<IJobCancellationPort, IJobCancellationPort> decorator)
    {
        var descriptors = services.Where(static d => d.ServiceType == typeof(IJobCancellationPort)).ToList();
        foreach (var descriptor in descriptors)
        {
            services.Remove(descriptor);
            services.Add(ServiceDescriptor.Describe(
                typeof(IJobCancellationPort),
                provider =>
                {
                    IJobCancellationPort inner;
                    if (descriptor.ImplementationInstance is IJobCancellationPort instance)
                    {
                        inner = instance;
                    }
                    else if (descriptor.ImplementationFactory is not null)
                    {
                        inner = (IJobCancellationPort)descriptor.ImplementationFactory(provider);
                    }
                    else
                    {
                        inner = (IJobCancellationPort)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
                    }

                    return decorator(inner);
                },
                descriptor.Lifetime));
        }
    }

    private static async Task OpenSubmitJobPageAsync(IPage page, string baseUrl)
    {
        await page.GotoAsync($"{baseUrl}/jobs/new", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator("[data-submit-job-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 10_000
        });
    }

    private static async Task FillValidSettingsAsync(
        IPage page,
        string unit,
        string stockLength,
        string bladeWidth,
        string minReusableRemnant)
    {
        await page.Locator("#settings-unit").SelectOptionAsync(unit);
        await page.Locator("#settings-stock-length").FillAsync(stockLength);
        await page.Locator("#settings-blade-width").FillAsync(bladeWidth);
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("RequireFullKerf");
        await page.Locator("#settings-min-reusable-remnant").FillAsync(minReusableRemnant);
    }

    private static async Task FillMinimalValidFormAsync(IPage page)
    {
        await FillValidSettingsAsync(page, unit: "mm", stockLength: "1000", bladeWidth: "3", minReusableRemnant: "50");
        await page.Locator("#demand-material").FillAsync("Steel");
        await page.Locator("#demand-profile").FillAsync("Box 40x40");
        await page.Locator("#demand-unit").SelectOptionAsync("mm");
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        await page.Locator("[name='demand[0].lineId']").FillAsync("P1");
        await page.Locator("[name='demand[0].length']").FillAsync("400");
        await page.Locator("[name='demand[0].quantity']").FillAsync("2");
    }

    private static async Task AssertNoBrowserStorageAsync(IPage page)
    {
        var counts = await page.EvaluateAsync<int[]>(
            "() => [window.localStorage.length, window.sessionStorage.length]");
        Assert.Equal(0, counts[0]);
        Assert.Equal(0, counts[1]);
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

    private enum SubmitFaultMode
    {
        None,
        ThrowBeforePersistOnce,
        PersistThenThrowOnce,
        PersistWaitAndThrowOnce,
        SeedConflictingPayloadOnce
    }

    private sealed class SubmitFaultState
    {
        public SubmitFaultMode Mode { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class FaultInjectingJobSubmissionPort : IJobSubmissionPort
    {
        private readonly IJobSubmissionPort _inner;
        private readonly SubmitFaultState _state;

        public FaultInjectingJobSubmissionPort(IJobSubmissionPort inner, SubmitFaultState state)
        {
            _inner = inner;
            _state = state;
        }

        public async Task<JobAcceptanceResult> AcceptAsync(JobSubmissionCommand command, CancellationToken cancellationToken = default)
        {
            var mode = _state.Mode;
            _state.Mode = SubmitFaultMode.None;

            if (mode == SubmitFaultMode.ThrowBeforePersistOnce)
            {
                throw new PersistenceUnavailableException("Simulated 503 outage before durable write.");
            }

            if (mode == SubmitFaultMode.PersistThenThrowOnce)
            {
                _ = await _inner.AcceptAsync(command, cancellationToken).ConfigureAwait(false);
                throw new PersistenceUnavailableException("Simulated 503 response drop after durable write.");
            }

            if (mode == SubmitFaultMode.PersistWaitAndThrowOnce)
            {
                _ = await _inner.AcceptAsync(command, cancellationToken).ConfigureAwait(false);
                _state.Entered.TrySetResult();
                await _state.Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                throw new PersistenceUnavailableException("Simulated delayed 503 response drop after durable write.");
            }

            if (mode == SubmitFaultMode.SeedConflictingPayloadOnce)
            {
                var conflictingCommand = new JobSubmissionCommand(
                    Guid.NewGuid(),
                    command.IdempotencyKey,
                    new string('f', 64),
                    command.TrustedOwner,
                    command.Problem,
                    command.EffectiveLimits,
                    command.SubmittedAtUtc);
                _ = await _inner.AcceptAsync(conflictingCommand, cancellationToken).ConfigureAwait(false);
            }

            return await _inner.AcceptAsync(command, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class GatedCancelState
    {
        private Guid _gatedJobId;
        private readonly TaskCompletionSource<InterruptionRecordResult> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ArmForJob(Guid jobId)
        {
            _gatedJobId = jobId;
        }

        public bool ShouldGate(Guid jobId)
        {
            return _gatedJobId != Guid.Empty && _gatedJobId == jobId;
        }

        public Task<InterruptionRecordResult> WaitForReleaseAsync()
        {
            Entered.TrySetResult();
            return _release.Task;
        }

        public void ReleaseWithPendingTimeout(Guid jobId)
        {
            var timeoutSnapshot = new JobStatusSnapshot(
                jobId,
                PersistedJobSeedBuilder.DefaultOwner,
                JobStatus.Running,
                new JobInterruption(JobInterruptionKind.Timeout, BaseTimeUtc.AddMinutes(2)),
                null,
                null,
                null,
                true,
                1,
                false,
                BaseTimeUtc,
                BaseTimeUtc.AddMinutes(2),
                null);
            _release.TrySetResult(new InterruptionRecordResult(
                InterruptionRecordOutcome.InterruptionRecordedPending,
                timeoutSnapshot));
        }
    }

    private sealed class GatedJobCancellationPort : IJobCancellationPort
    {
        private readonly IJobCancellationPort _inner;
        private readonly GatedCancelState _state;

        public GatedJobCancellationPort(IJobCancellationPort inner, GatedCancelState state)
        {
            _inner = inner;
            _state = state;
        }

        public Task<InterruptionRecordResult> RequestCancellationAsync(
            Guid jobId,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            if (_state.ShouldGate(jobId))
            {
                return _state.WaitForReleaseAsync();
            }

            return _inner.RequestCancellationAsync(jobId, utcNow, cancellationToken);
        }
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
        private readonly string _connectionString;
        private readonly bool _enableWorker;
        private readonly Action<IServiceCollection>? _configureServices;
        private IHost? _kestrelHost;

        public RealKestrelFactory(
            string connectionString,
            bool enableWorker,
            Action<IServiceCollection>? configureServices = null)
        {
            _connectionString = connectionString;
            _enableWorker = enableWorker;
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
            builder.UseSetting("ConnectionStrings:CuttingOptimizer", _connectionString);
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CuttingOptimizer"] = _connectionString,
                    ["TrustedOwnership:OwnerId"] = PersistedJobSeedBuilder.DefaultOwner
                });
            });
            builder.ConfigureServices(services =>
            {
                if (!_enableWorker)
                {
                    var workers = services
                        .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                        .ToList();
                    foreach (var worker in workers)
                    {
                        services.Remove(worker);
                    }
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
