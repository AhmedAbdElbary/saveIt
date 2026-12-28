using System.Text;
using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Trait("Category", "Browser")]
public sealed class FullJourneyBrowserTests : IClassFixture<FullStackBrowserHostFixture>
{
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 27, 18, 0, 0, DateTimeKind.Utc);

    private const string ValidImportedSettingsJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "1000",
          "bladeWidth": "3",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
          "startTrim": "5",
          "endTrim": "5",
          "minReusableRemnant": "50",
          "objective": "WasteThenBars"
        }
        """;

    private const string InvalidIncompatibleSettingsJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "500",
          "bladeWidth": "3",
          "kerfAccountingMode": "ConservativePerPiece",
          "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
          "startTrim": "0",
          "endTrim": "0",
          "minReusableRemnant": "10",
          "objective": "BarsThenWaste"
        }
        """;

    private readonly FullStackBrowserHostFixture _fixture;

    public FullJourneyBrowserTests(FullStackBrowserHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Full_import_to_pdf_download_journey_preserves_historical_settings_and_preview_has_zero_side_effects()
    {
        await using var session = await _fixture.StartIsolatedAsync(enableWorker: true);
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = BrowserTestSupport.AttachTracking(page, session.BaseUrl);

        // 1) Home page loads bundled Carbon assets & IBM Plex Sans with zero external/CDN requests and zero axe violations.
        await page.GotoAsync($"{session.BaseUrl}/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.Contains(tracker.LoadedCssUrls, static url => url.Contains("carbon", StringComparison.OrdinalIgnoreCase));
        var loadedFonts = await page.EvaluateAsync<string[]>("""
            async () => {
                await document.fonts.ready;
                return [...document.fonts].filter(f => f.status === 'loaded').map(f => f.family);
            }
            """);
        Assert.Contains(loadedFonts, static family => family.Contains("IBM Plex Sans", StringComparison.OrdinalIgnoreCase));
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Full journey: /");

        // 2) /settings: import -> export round-trip -> invalid file rejection -> live preview activity.
        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/settings",
            ".saveit-settings-root[data-interactive='true']");

        await page.Locator("#settings-import-file").SetInputFilesAsync(new FilePayload
        {
            Name = "shop-mm.json",
            MimeType = "application/json",
            Buffer = Encoding.UTF8.GetBytes(ValidImportedSettingsJson)
        });
        await WaitForFileStatusAsync(page, "imported");
        await BrowserTestSupport.ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
        await BrowserTestSupport.ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-status", "Ready");

        var exportDownload = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("#settings-export-button").ClickAsync();
        });
        await WaitForFileStatusAsync(page, "exported");
        Assert.Equal("cutting-optimizer-settings.json", exportDownload.SuggestedFilename);
        var exportedBytes = await BrowserTestSupport.ReadDownloadBytesAsync(exportDownload);
        Assert.False(exportedBytes.Length >= 3 && exportedBytes[0] == 0xEF && exportedBytes[1] == 0xBB && exportedBytes[2] == 0xBF);
        var exportedText = Encoding.UTF8.GetString(exportedBytes);
        Assert.DoesNotContain("\r\n", exportedText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"demand\"", exportedText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ownerId\"", exportedText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"results\"", exportedText, StringComparison.Ordinal);
        Assert.Contains("\"actualCutBoundaryPolicy\": \"AllowPartialKerfAtStockEnd\"", exportedText, StringComparison.Ordinal);
        Assert.Contains("\"objective\": \"WasteThenBars\"", exportedText, StringComparison.Ordinal);

        // Reject invalid incompatible file without mutating active draft.
        var revisionBeforeBadUpload = await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision");
        await page.Locator("#settings-import-file").SetInputFilesAsync(new FilePayload
        {
            Name = "invalid-incompatible.json",
            MimeType = "application/json",
            Buffer = Encoding.UTF8.GetBytes(InvalidIncompatibleSettingsJson)
        });
        await WaitForFileStatusAsync(page, "error");
        await Assertions.Expect(page.Locator(".saveit-settings-file-feedback .cds--inline-notification"))
            .ToHaveAttributeAsync("role", "alert");
        var feedbackText = await page.Locator(".saveit-settings-file-feedback").InnerTextAsync();
        Assert.Contains(PortableSettingsErrorCodes.IncompatiblePolicy, feedbackText, StringComparison.Ordinal);
        Assert.Equal(revisionBeforeBadUpload, await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision"));
        await BrowserTestSupport.ExpectValueAsync(page, "#settings-stock-length", "1000");
        await BrowserTestSupport.ExpectValueAsync(page, "#settings-kerf-accounting-mode", "ActualCut");
        await BrowserTestSupport.ExpectValueAsync(page, "#settings-actual-cut-boundary-policy", "AllowPartialKerfAtStockEnd");

        // Trigger per-setting preview activity and sample switching.
        await page.Locator("#preview-sample-select").SelectOptionAsync("trimmed-bar");
        await BrowserTestSupport.ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-sample", "trimmed-bar");
        await page.Locator("#settings-start-trim").FocusAsync();
        await BrowserTestSupport.ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "startTrim");
        await Assertions.Expect(page.Locator(".saveit-svg-segment[data-segment-type='StartTrim'][data-highlighted='true']"))
            .ToHaveCountAsync(1);
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Full journey: /settings");

        // Verify preview + settings file round-trip created ZERO jobs, attempts, or usage rows in PG 18.
        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(session.Database))
        {
            Assert.Equal(0, await checkDb.Jobs.CountAsync());
            Assert.Equal(0, await checkDb.JobAttempts.CountAsync());
            Assert.Equal(0, await checkDb.JobUsageRecords.CountAsync());
        }

        // 3) /jobs/new: import exported canonical JSON + enter manual demand rows (independent cm unit) -> durable accept -> poll to Succeeded.
        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs/new",
            "[data-submit-job-page='true'][data-interactive='true']");

        await page.Locator("#settings-import-file").SetInputFilesAsync(new FilePayload
        {
            Name = exportDownload.SuggestedFilename,
            MimeType = "application/json",
            Buffer = exportedBytes
        });
        await WaitForFileStatusAsync(page, "imported");
        await BrowserTestSupport.ExpectValueAsync(page, "#settings-stock-length", "1000");

        await page.Locator("#demand-material").FillAsync("Aluminum");
        await page.Locator("#demand-profile").FillAsync("Angle-30x30");
        await page.Locator("#demand-unit").SelectOptionAsync("cm");
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        await page.Locator("[name='demand[0].lineId']").FillAsync("P1");
        await page.Locator("[name='demand[0].length']").FillAsync("30");
        await page.Locator("[name='demand[0].quantity']").FillAsync("2");
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        await page.Locator("[name='demand[1].lineId']").FillAsync("P2");
        await page.Locator("[name='demand[1].length']").FillAsync("35");
        await page.Locator("[name='demand[1].quantity']").FillAsync("1");

        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-accepted='true']"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 10_000 });

        var controlPanel = page.Locator("[data-job-control-panel='true']");
        var jobIdText = await controlPanel.GetAttributeAsync("data-job-id");
        Assert.True(Guid.TryParseExact(jobIdText, "D", out var jobId));

        await Assertions.Expect(page.Locator("[data-active-job-status='Succeeded']"))
            .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 20_000 });
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Full journey: /jobs/new (Succeeded)");

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(session.Database))
        {
            var jobs = await checkDb.Jobs.ToListAsync();
            Assert.Single(jobs);
            Assert.Equal(jobId, jobs[0].JobId);
            Assert.Equal(JobStatus.Succeeded, jobs[0].Status);
            Assert.Single(await checkDb.JobUsageRecords.ToListAsync());
        }

        // 4) Follow link to /jobs/{id} and verify saved plan, usage audit, non-color cues, and optimality disclaimer.
        await page.Locator("[data-view-saved-job='true']").ClickAsync();
        await page.Locator("[data-job-detail-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5_000
        });
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-optimality-proven='true']"))
            .ToContainTextAsync("Optimality proven: No (heuristic search)");
        await Assertions.Expect(page.Locator("[data-usage-eligible='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-status-badge='true'] svg")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("tr[data-attempt-number='1']")).ToHaveAttributeAsync("data-execution-evidence", "Executed");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Full journey: /jobs/{id}");

        // 5) Edit /settings to confirm historical job snapshot and PDF output stay immutable (and still 1 DB job).
        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/settings",
            ".saveit-settings-root[data-interactive='true']");
        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await page.Locator("#settings-stock-length").FillAsync("500");
        await page.Locator("#settings-blade-width").FillAsync("1");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("RequireFullKerf");
        await page.Locator("#settings-objective").SelectOptionAsync("BarsThenWaste");

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(session.Database))
        {
            Assert.Equal(1, await checkDb.Jobs.CountAsync());
        }

        // 6) Verify /jobs list displays the saved job with explicit UTC timestamp and passes a11y.
        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs",
            "[data-jobs-page='true'][data-interactive='true']");
        await Assertions.Expect(page.Locator($"[data-job-row-id='{jobId:D}']")).ToBeVisibleAsync();
        await BrowserTestSupport.ExpectTextAsync(page, "[data-jobs-table='true']", "UTC");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Full journey: /jobs");

        // 7) Navigate back to /jobs/{id}, download real PDF, and inspect semantically with PdfPig.
        await page.Locator($"[data-job-link='{jobId:D}']").ClickAsync();
        await page.Locator("[data-job-detail-page='true'][data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5_000
        });
        var pdfDownload = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        });
        Assert.Equal($"cut-sheet-{jobId:D}.pdf", pdfDownload.SuggestedFilename);
        await Assertions.Expect(page.Locator("[data-pdf-download-status='downloaded'] [role='status']")).ToBeVisibleAsync();

        var pdfBytes = await BrowserTestSupport.ReadDownloadBytesAsync(pdfDownload);
        var pdf = BrowserTestSupport.InspectPdf(pdfBytes);
        Assert.True(pdf.PageCount >= 1);
        Assert.Contains(jobId.ToString("D"), pdf.Text, StringComparison.Ordinal);
        Assert.Contains("Aluminum", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("Angle-30x30", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("Succeeded", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("AllowPartialKerfAtStockEnd", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("WasteThenBars", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("1000 mm", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("3 mm", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("Material balance:", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("Optimality proven: false (heuristic plan)", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("P1", pdf.Text, StringComparison.Ordinal);
        Assert.Contains("P2", pdf.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("500 cm", pdf.Text, StringComparison.Ordinal);
        Assert.Contains(pdf.FontNames, static name => name.Contains("IBMPlexSans", StringComparison.OrdinalIgnoreCase));

        await BrowserTestSupport.AssertNoBrowserStorageAsync(page);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Invalid_settings_rows_and_fresh_bar_fit_create_zero_db_jobs_and_support_keyboard_navigation()
    {
        await using var session = await _fixture.StartIsolatedAsync(enableWorker: false);
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = BrowserTestSupport.AttachTracking(page, session.BaseUrl);

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs/new",
            "[data-submit-job-page='true'][data-interactive='true']");

        // Keyboard Tab order check across settings inputs.
        await page.Locator("#settings-unit").FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        Assert.Equal("settings-stock-length", await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));

        // 1) Incompatible settings policy -> rejected, 0 DB jobs.
        await BrowserTestSupport.FillValidMmSettingsAsync(
            page,
            stock: "100",
            blade: "3",
            kerfMode: "ConservativePerPiece",
            minRemnant: "0",
            boundaryPolicy: "AllowPartialKerfAtStockEnd");
        await page.Locator("#demand-material").FillAsync("Steel");
        await page.Locator("#demand-profile").FillAsync("Flat-40");
        await page.Locator("#demand-unit").SelectOptionAsync("mm");
        await page.Locator("[data-add-demand-row='true']").ClickAsync();
        await page.Locator("[name='demand[0].lineId']").FillAsync("R1");
        await page.Locator("[name='demand[0].length']").FillAsync("50");
        await page.Locator("[name='demand[0].quantity']").FillAsync("1");

        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-validation-error='true']")).ToBeVisibleAsync();
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "/jobs/new (incompatible policy rejected)");

        // 2) Invalid demand row (zero quantity) -> rejected, 0 DB jobs.
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("RequireFullKerf");
        await page.Locator("[name='demand[0].quantity']").FillAsync("0");
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-validation-error='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[name='demand[0].quantity']")).ToHaveAttributeAsync("aria-invalid", "true");

        // 3) Fresh-bar infeasibility (100 stock, 3 blade, ActualCut + RequireFullKerf, piece 99 mm) -> rejected, 0 DB jobs.
        await page.Locator("[name='demand[0].length']").FillAsync("99");
        await page.Locator("[name='demand[0].quantity']").FillAsync("1");
        await page.Locator("[data-submit-job='true']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-submit-validation-error='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[name='demand[0].length']")).ToHaveAttributeAsync("aria-invalid", "true");
        var describedBy = await page.Locator("[name='demand[0].length']").GetAttributeAsync("aria-describedby");
        Assert.False(string.IsNullOrWhiteSpace(describedBy));
        var errorId = describedBy!.Split(' ', StringSplitOptions.RemoveEmptyEntries).First();
        var errorText = await page.Locator($"#{errorId}").InnerTextAsync();
        Assert.Contains("kerf", errorText, StringComparison.OrdinalIgnoreCase);

        await using (var checkDb = PersistedJobSeedBuilder.CreateDbContext(session.Database))
        {
            Assert.Equal(0, await checkDb.Jobs.CountAsync());
        }

        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "/jobs/new (fresh-bar fit rejected)");
        await BrowserTestSupport.AssertNoBrowserStorageAsync(page);
        tracker.AssertClean();
    }

    [Theory]
    [InlineData(320, 640, "320px")]
    [InlineData(375, 812, "375px")]
    public async Task All_routes_reflow_without_horizontal_overflow_and_pass_a11y(
        int width,
        int height,
        string label)
    {
        await using var session = await _fixture.StartIsolatedAsync(enableWorker: false);
        var succeededSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(session.Database))
        {
            await succeededSeed.SaveAsync(setupDb);
        }

        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = height }
        });
        var page = await context.NewPageAsync();
        var tracker = BrowserTestSupport.AttachTracking(page, session.BaseUrl);

        await page.GotoAsync($"{session.BaseUrl}/", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await BrowserTestSupport.AssertNoHorizontalOverflowAsync(page, $"/ ({label})");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, $"/ ({label})");

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/settings",
            ".saveit-settings-root[data-interactive='true']");
        await BrowserTestSupport.FillValidMmSettingsAsync(page, stock: "100", blade: "3", kerfMode: "ActualCut", minRemnant: "10");
        await BrowserTestSupport.ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-status", "Ready");
        await BrowserTestSupport.AssertNoHorizontalOverflowAsync(page, $"/settings ({label})");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, $"/settings ({label})");

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs/new",
            "[data-submit-job-page='true'][data-interactive='true']");
        await BrowserTestSupport.AssertNoHorizontalOverflowAsync(page, $"/jobs/new ({label})");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, $"/jobs/new ({label})");

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs",
            "[data-jobs-page='true'][data-interactive='true']");
        await Assertions.Expect(page.Locator($"[data-job-row-id='{succeededSeed.Job.JobId:D}']")).ToBeVisibleAsync();
        await BrowserTestSupport.AssertNoHorizontalOverflowAsync(page, $"/jobs ({label})");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, $"/jobs ({label})");

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs/{succeededSeed.Job.JobId:D}",
            "[data-job-detail-page='true'][data-interactive='true']");
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Succeeded");
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-usage-audit-section='true']")).ToBeVisibleAsync();
        await BrowserTestSupport.AssertNoHorizontalOverflowAsync(page, $"/jobs/{{id}} ({label})");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, $"/jobs/{{id}} ({label})");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Seeded_interrupted_failed_unknown_duration_and_retry_pending_jobs_never_render_as_false_success()
    {
        await using var session = await _fixture.StartIsolatedAsync(enableWorker: false);

        var cancelledWithPlan = PersistedJobSeedBuilder.CreateCancelledJob(BaseTimeUtc, started: true, retainPlan: true);
        var cancelledNoPlan = PersistedJobSeedBuilder.CreateCancelledJob(BaseTimeUtc.AddMinutes(1), started: false, retainPlan: false);
        var timedOutWithPlan = PersistedJobSeedBuilder.CreateTimedOutJob(BaseTimeUtc.AddMinutes(2), retainPlan: true);
        var timedOutNoPlan = PersistedJobSeedBuilder.CreateTimedOutJob(BaseTimeUtc.AddMinutes(3), retainPlan: false);
        var failedNoPlan = PersistedJobSeedBuilder.CreateFailedJob(BaseTimeUtc.AddMinutes(4), JobFailureReason.SolverFailed);
        var retryPending = PersistedJobSeedBuilder.CreateRetryPendingJob(BaseTimeUtc.AddMinutes(5), priorAttemptStarted: true);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(session.Database))
        {
            await cancelledWithPlan.SaveAsync(setupDb);
            await cancelledNoPlan.SaveAsync(setupDb);
            await timedOutWithPlan.SaveAsync(setupDb);
            await timedOutNoPlan.SaveAsync(setupDb);
            await failedNoPlan.SaveAsync(setupDb);
            await retryPending.SaveAsync(setupDb);
        }

        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = BrowserTestSupport.AttachTracking(page, session.BaseUrl);

        // Cancelled with retained plan: warning banner, NOT Succeeded, shows retained plan.
        await OpenJobDetailAsync(page, session.BaseUrl, cancelledWithPlan.Job.JobId);
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Cancelled");
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true']")).ToContainTextAsync("not a succeeded completed job");
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-optimality-proven='true']")).ToContainTextAsync("Optimality proven: No (heuristic search)");
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Outcome: Cancelled with plan");

        // Cancelled without plan (unstarted): warning banner, no result, not usage-eligible.
        await OpenJobDetailAsync(page, session.BaseUrl, cancelledNoPlan.Job.JobId);
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Cancelled");
        await Assertions.Expect(page.Locator("[data-terminal-no-plan-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-usage-eligible='false']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Outcome: Cancelled without plan");

        // TimedOut with retained plan: warning banner, NOT Succeeded, shows retained plan.
        await OpenJobDetailAsync(page, session.BaseUrl, timedOutWithPlan.Job.JobId);
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "TimedOut");
        await Assertions.Expect(page.Locator("[data-interrupted-retained-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Outcome: TimedOut with plan");

        // TimedOut without plan: warning banner, no result.
        await OpenJobDetailAsync(page, session.BaseUrl, timedOutNoPlan.Job.JobId);
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "TimedOut");
        await Assertions.Expect(page.Locator("[data-terminal-no-plan-banner='true'] .cds--inline-notification--warning")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Outcome: TimedOut without plan");

        // Failed without plan: error banner, failure reason, no result.
        await OpenJobDetailAsync(page, session.BaseUrl, failedNoPlan.Job.JobId);
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Failed");
        await Assertions.Expect(page.Locator("[data-terminal-no-plan-banner='true'] .cds--inline-notification--error")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-failure-reason='true']")).ToContainTextAsync("SolverFailed");
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Outcome: Failed");

        // Retry-pending after crash post-start: non-terminal Queued (NOT Succeeded), Unknown crash evidence & Unknown duration, usage-eligible true.
        await OpenJobDetailAsync(page, session.BaseUrl, retryPending.Job.JobId);
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Queued");
        await Assertions.Expect(page.Locator("[data-non-terminal-banner='true']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-usage-eligible='true']")).ToBeVisibleAsync();
        var attemptRow = page.Locator("tr[data-attempt-number='1']");
        await Assertions.Expect(attemptRow).ToHaveAttributeAsync("data-execution-evidence", "Unknown");
        await Assertions.Expect(attemptRow.Locator("[data-attempt-duration='true']")).ToHaveTextAsync("Unknown");
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "Outcome: Retry-pending (Unknown duration)");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Persistence_failure_ui_presents_explicit_503_alert_without_false_success()
    {
        await using var unconfigured = _fixture.StartUnconfiguredHost();
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = BrowserTestSupport.AttachTracking(page, unconfigured.BaseUrl);

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{unconfigured.BaseUrl}/jobs",
            "[data-jobs-page='true'][data-interactive='true']");
        await Assertions.Expect(page.Locator("[data-persistence-unavailable='true']"))
            .ToContainTextAsync("503 Persistence unavailable");
        Assert.Equal(0, await page.Locator("[data-jobs-empty='true']").CountAsync());
        Assert.Equal(0, await page.Locator("[data-job-row-id]").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "/jobs (503 Persistence unavailable)");

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{unconfigured.BaseUrl}/jobs/{Guid.NewGuid():D}",
            "[data-job-detail-page='true'][data-interactive='true']");
        await Assertions.Expect(page.Locator("[data-persistence-unavailable='true']"))
            .ToContainTextAsync("503 Persistence unavailable");
        Assert.Equal(0, await page.Locator("[data-job-status-card='true']").CountAsync());
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "/jobs/{id} (503 Persistence unavailable)");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Configured_db_query_failure_ui_presents_accessible_alert_without_false_success()
    {
        // Isolated PostgreSQL 18 database without migrations so real queries fail deterministically.
        await using var session = await _fixture.StartIsolatedAsync(enableWorker: false, applyMigrations: false);
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = BrowserTestSupport.AttachTracking(page, session.BaseUrl);

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs",
            "[data-jobs-page='true'][data-interactive='true']");
        var jobsError = page.Locator("[data-jobs-error='true']");
        await Assertions.Expect(jobsError).ToBeVisibleAsync();
        await Assertions.Expect(jobsError.Locator("[role='alert']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-jobs-empty='true']").CountAsync());
        Assert.Equal(0, await page.Locator("[data-job-row-id]").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "/jobs (configured DB query failure)");

        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{session.BaseUrl}/jobs/{Guid.NewGuid():D}",
            "[data-job-detail-page='true'][data-interactive='true']");
        var detailError = page.Locator("[data-job-load-error='true']");
        await Assertions.Expect(detailError).ToBeVisibleAsync();
        await Assertions.Expect(detailError.Locator("[role='alert']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-job-status-card='true']").CountAsync());
        Assert.Equal(0, await page.Locator("[data-job-result-section='true']").CountAsync());
        await BrowserTestSupport.AssertNoAxeViolationsAsync(page, "/jobs/{id} (configured DB query failure)");

        tracker.AssertClean();
    }

    private static async Task OpenJobDetailAsync(IPage page, string baseUrl, Guid jobId)
    {
        await BrowserTestSupport.OpenInteractivePageAsync(
            page,
            $"{baseUrl}/jobs/{jobId:D}",
            "[data-job-detail-page='true'][data-interactive='true']");
    }

    private static async Task WaitForFileStatusAsync(IPage page, string expectedStatus)
    {
        await page.Locator($".saveit-settings-file-feedback[data-file-status='{expectedStatus}']").WaitForAsync(
            new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Visible,
                Timeout = 10_000
            });
    }
}
