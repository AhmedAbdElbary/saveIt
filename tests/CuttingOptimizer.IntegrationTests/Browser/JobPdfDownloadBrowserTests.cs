using System.Net;
using System.Text;
using System.Text.Json;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Reporting;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;
using CuttingOptimizer.Web.Http;
using CuttingOptimizer.Web.Workers;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;
using UglyToad.PdfPig;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Browser")]
public sealed class JobPdfDownloadBrowserTests : IAsyncLifetime
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];
    private static readonly DateTime BaseTimeUtc = new(2026, 12, 27, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private readonly PostgreSqlContainerFixture _pgFixture;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public JobPdfDownloadBrowserTests(PostgreSqlContainerFixture pgFixture)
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
    public async Task Succeeded_and_cancelled_retained_plan_jobs_download_valid_pdfs_via_click_and_keyboard()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var historicalProblem = PersistedJobSeedBuilder.CreateSampleProblem(
            unit: LengthUnit.Centimeter,
            material: "Aluminum",
            profile: "Angle-25x25",
            kerfMode: KerfAccountingMode.ActualCut,
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            objective: OptimizationObjective.WasteThenBars,
            stockInternalUnits: 160_000,
            bladeWidthInternalUnits: 4_800,
            startTrimInternalUnits: 1_600,
            endTrimInternalUnits: 1_600,
            minimumReusableInternalUnits: 16_000,
            pieces: [new RequiredPiece("HIST-UI-1", LengthOperations.FromInternalUnits(96_000, LengthUnit.Centimeter, allowZero: false), 1)]);
        var succeededSeed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc, problem: historicalProblem);
        var cancelledSeed = PersistedJobSeedBuilder.CreateCancelledJob(
            BaseTimeUtc.AddMinutes(1),
            started: true,
            retainPlan: true,
            rawSolverTerminationReason: SolverTerminationReason.Completed);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await succeededSeed.SaveAsync(setupDb);
            await cancelledSeed.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: false);

        // Alter settings draft on /settings to confirm downloaded PDF keeps historical snapshot.
        await page.GotoAsync($"{host.BaseUrl}/settings", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".saveit-settings-root[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await page.Locator("#settings-stock-length").FillAsync("9999");

        // 1) Click download on Succeeded job.
        await OpenJobDetailAsync(page, host.BaseUrl, succeededSeed.Job.JobId.ToString("D"));
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (Succeeded with PDF button)");

        var clickDownload = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        });
        Assert.Equal($"cut-sheet-{succeededSeed.Job.JobId:D}.pdf", clickDownload.SuggestedFilename);
        var succeededBytes = await ReadDownloadBytesAsync(clickDownload);
        AssertStartsWithPdfHeader(succeededBytes);
        using (var pdf = PdfDocument.Open(succeededBytes))
        {
            var text = ExtractAllText(pdf);
            Assert.Contains(succeededSeed.Job.JobId.ToString("D"), text, StringComparison.Ordinal);
            Assert.Contains("Aluminum", text, StringComparison.Ordinal);
            Assert.Contains("Angle-25x25", text, StringComparison.Ordinal);
            Assert.Contains("Succeeded", text, StringComparison.Ordinal);
            Assert.Contains("AllowPartialKerfAtStockEnd", text, StringComparison.Ordinal);
            Assert.Contains("WasteThenBars", text, StringComparison.Ordinal);
            Assert.Contains("HIST-UI-1", text, StringComparison.Ordinal);
            Assert.Contains("Optimality proven", text, StringComparison.Ordinal);
            Assert.Contains("false", text, StringComparison.Ordinal);
        }

        await Assertions.Expect(page.Locator("[data-pdf-download-status='downloaded']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-pdf-download-status='downloaded'] [role='status']")).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator("[data-pdf-download-status='error']").CountAsync());

        // 2) Keyboard Enter activation on Succeeded job restores focus.
        var button = page.Locator("[data-pdf-download-button='true']");
        await button.FocusAsync();
        var enterDownload = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Keyboard.PressAsync("Enter");
        });
        Assert.Equal($"cut-sheet-{succeededSeed.Job.JobId:D}.pdf", enterDownload.SuggestedFilename);
        AssertStartsWithPdfHeader(await ReadDownloadBytesAsync(enterDownload));
        await Assertions.Expect(button).ToBeFocusedAsync();

        // 3) Keyboard Space activation on Cancelled job with retained plan renders interrupted banner in PDF.
        await OpenJobDetailAsync(page, host.BaseUrl, cancelledSeed.Job.JobId.ToString("D"));
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (Cancelled retained plan with PDF button)");

        var cancelledButton = page.Locator("[data-pdf-download-button='true']");
        await cancelledButton.FocusAsync();
        var spaceDownload = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Keyboard.PressAsync("Space");
        });
        Assert.Equal($"cut-sheet-{cancelledSeed.Job.JobId:D}.pdf", spaceDownload.SuggestedFilename);
        var cancelledBytes = await ReadDownloadBytesAsync(spaceDownload);
        AssertStartsWithPdfHeader(cancelledBytes);
        using (var pdf = PdfDocument.Open(cancelledBytes))
        {
            var text = ExtractAllText(pdf);
            Assert.Contains("INTERRUPTED RESULT", text, StringComparison.Ordinal);
            Assert.Contains("STATUS: Cancelled", text, StringComparison.Ordinal);
            Assert.Contains("Completed", text, StringComparison.Ordinal);
            Assert.Contains("Optimality proven: false", text, StringComparison.Ordinal);
        }

        await Assertions.Expect(cancelledButton).ToBeFocusedAsync();
        tracker.AssertClean();
    }

    [Fact]
    public async Task Download_button_disables_while_in_flight_preventing_duplicate_requests_and_restores_focus()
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
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: false);

        var requestEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetchCount = 0;

        await page.RouteAsync("**/api/v1/jobs/*/report.pdf", async route =>
        {
            Interlocked.Increment(ref fetchCount);
            requestEntered.TrySetResult();
            await releaseRequest.Task.WaitAsync(WaitTimeout);
            await route.ContinueAsync();
        });

        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));
        var button = page.Locator("[data-pdf-download-button='true']");
        await button.FocusAsync();

        var downloadTask = page.WaitForDownloadAsync();
        await page.Keyboard.PressAsync("Enter");
        await requestEntered.Task.WaitAsync(WaitTimeout);

        await Assertions.Expect(button).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("[data-pdf-download='true']")).ToHaveAttributeAsync("data-downloading", "true");
        await Assertions.Expect(button).ToContainTextAsync("Downloading PDF...");

        // Attempt duplicate DOM click while disabled; no second fetch should start.
        await page.EvaluateAsync("() => document.getElementById('job-pdf-download-button')?.click()");
        Assert.Equal(1, Volatile.Read(ref fetchCount));

        releaseRequest.TrySetResult();
        var download = await downloadTask.WaitAsync(WaitTimeout);
        Assert.Equal($"cut-sheet-{seed.Job.JobId:D}.pdf", download.SuggestedFilename);
        AssertStartsWithPdfHeader(await ReadDownloadBytesAsync(download));

        await Assertions.Expect(button).ToBeEnabledAsync();
        await Assertions.Expect(page.Locator("[data-pdf-download='true']")).ToHaveAttributeAsync("data-downloading", "false");
        await Assertions.Expect(button).ToBeFocusedAsync();
        Assert.Equal(1, Volatile.Read(ref fetchCount));

        tracker.AssertClean();
    }

    [Fact]
    public async Task Real_server_409_404_and_500_failures_render_accessible_alerts_without_claiming_download()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var queued = PersistedJobSeedBuilder.CreateQueuedJob(BaseTimeUtc);
        var failed = PersistedJobSeedBuilder.CreateFailedJob(BaseTimeUtc.AddMinutes(1), JobFailureReason.SolverFailed);
        var cjkProblem = PersistedJobSeedBuilder.CreateSampleProblem(material: "Steel \u92FC");
        var cjkSucceeded = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc.AddMinutes(2), problem: cjkProblem);

        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await queued.SaveAsync(setupDb);
            await failed.SaveAsync(setupDb);
            await cjkSucceeded.SaveAsync(setupDb);
        }

        await using var host = StartKestrelHost(db.ConnectionString);
        await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: true);
        var downloadEvents = 0;
        page.Download += (_, _) =>
        {
            Interlocked.Increment(ref downloadEvents);
        };

        // 409 job_not_terminal on Queued job.
        await OpenJobDetailAsync(page, host.BaseUrl, queued.Job.JobId.ToString("D"));
        await Assertions.Expect(page.Locator("[data-pdf-no-plan-hint='true']")).ToBeVisibleAsync();
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (Queued with PDF button)");

        await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        var alert409 = page.Locator("[data-pdf-download-status='error']");
        await Assertions.Expect(alert409).ToBeVisibleAsync();
        await Assertions.Expect(alert409).ToHaveAttributeAsync("data-pdf-http-status", "409");
        await Assertions.Expect(alert409).ToHaveAttributeAsync("data-pdf-error-code", ApiContractConstants.ErrorCodes.JobNotTerminal);
        await Assertions.Expect(alert409.Locator("[role='alert']")).ToContainTextAsync("409 Job not terminal");
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Queued");
        Assert.Equal(0, await page.Locator("[data-pdf-download-status='downloaded']").CountAsync());
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (409 PDF alert)");

        // 404 result_not_available on Failed job (no retained plan).
        await OpenJobDetailAsync(page, host.BaseUrl, failed.Job.JobId.ToString("D"));
        await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        var alert404 = page.Locator("[data-pdf-download-status='error']");
        await Assertions.Expect(alert404).ToBeVisibleAsync();
        await Assertions.Expect(alert404).ToHaveAttributeAsync("data-pdf-http-status", "404");
        await Assertions.Expect(alert404).ToHaveAttributeAsync("data-pdf-error-code", ApiContractConstants.ErrorCodes.ResultNotAvailable);
        await Assertions.Expect(alert404.Locator("[role='alert']")).ToContainTextAsync("404 Result not available");
        await Assertions.Expect(page.Locator("[data-job-status-card='true']")).ToHaveAttributeAsync("data-job-status", "Failed");

        // 500 report_rendering_failed from real SkiaCutSheetPdfRenderer rejecting uncovered U+92FC.
        await OpenJobDetailAsync(page, host.BaseUrl, cjkSucceeded.Job.JobId.ToString("D"));
        await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        var alert500 = page.Locator("[data-pdf-download-status='error']");
        await Assertions.Expect(alert500).ToBeVisibleAsync();
        await Assertions.Expect(alert500).ToHaveAttributeAsync("data-pdf-http-status", "500");
        await Assertions.Expect(alert500).ToHaveAttributeAsync("data-pdf-error-code", ApiContractConstants.ErrorCodes.ReportRenderingFailed);
        var alert500Text = await alert500.InnerTextAsync();
        Assert.Contains("500 Report rendering failed", alert500Text, StringComparison.Ordinal);
        Assert.DoesNotContain("U+92FC", alert500Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IBMPlexSans", alert500Text, StringComparison.OrdinalIgnoreCase);
        await Assertions.Expect(page.Locator("[data-job-result-section='true']")).ToBeVisibleAsync();

        Assert.Equal(0, Volatile.Read(ref downloadEvents));
        tracker.AssertClean();
    }

    [Fact]
    public async Task Real_server_504_timeout_and_503_renderer_busy_render_accessible_alerts()
    {
        await using var db = await _pgFixture.CreateDatabaseAsync();
        await PersistedJobSeedBuilder.ApplyMigrationsAsync(db);

        var seed = PersistedJobSeedBuilder.CreateSucceededJob(BaseTimeUtc);
        await using (var setupDb = PersistedJobSeedBuilder.CreateDbContext(db))
        {
            await seed.SaveAsync(setupDb);
        }

        // 1) Real 504 report_render_timeout.
        await using (var timeoutHost = StartKestrelHost(
            db.ConnectionString,
            configOverrides: new Dictionary<string, string?>
            {
                ["ReportRendering:RenderTimeout"] = "00:00:00.150"
            },
            configureServices: services =>
            {
                services.RemoveAll<ICutSheetPdfRenderer>();
                services.AddSingleton<ICutSheetPdfRenderer>(new SlowCooperativePdfRenderer(TimeSpan.FromSeconds(5)));
            }))
        {
            await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
                AcceptDownloads = true
            });
            var page = await context.NewPageAsync();
            var tracker = AttachTracking(page, timeoutHost.BaseUrl, allowReportFailures: true);

            await OpenJobDetailAsync(page, timeoutHost.BaseUrl, seed.Job.JobId.ToString("D"));
            await page.Locator("[data-pdf-download-button='true']").ClickAsync();

            var alert504 = page.Locator("[data-pdf-download-status='error']");
            await Assertions.Expect(alert504).ToBeVisibleAsync();
            await Assertions.Expect(alert504).ToHaveAttributeAsync("data-pdf-http-status", "504");
            await Assertions.Expect(alert504).ToHaveAttributeAsync("data-pdf-error-code", ApiContractConstants.ErrorCodes.ReportRenderTimeout);
            await Assertions.Expect(alert504.Locator("[role='alert']")).ToContainTextAsync("504 Report render timeout");
            Assert.Equal(0, await page.Locator("[data-pdf-download-status='downloaded']").CountAsync());
            tracker.AssertClean();
        }

        // 2) Real 503 report_renderer_busy when single render slot is saturated.
        var barrierRenderer = new BarrierPdfRenderer();
        await using (var busyHost = StartKestrelHost(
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
                services.AddSingleton<ICutSheetPdfRenderer>(barrierRenderer);
            }))
        {
            using var httpClient = new HttpClient { BaseAddress = new Uri(busyHost.BaseUrl) };
            var holderTask = httpClient.GetAsync($"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
            await barrierRenderer.Entered.Task.WaitAsync(WaitTimeout);

            try
            {
                await using var context = await _browser!.NewContextAsync(new BrowserNewContextOptions
                {
                    ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
                    AcceptDownloads = true
                });
                var page = await context.NewPageAsync();
                var tracker = AttachTracking(page, busyHost.BaseUrl, allowReportFailures: true);

                await OpenJobDetailAsync(page, busyHost.BaseUrl, seed.Job.JobId.ToString("D"));
                await page.Locator("[data-pdf-download-button='true']").ClickAsync();

                var alert503 = page.Locator("[data-pdf-download-status='error']");
                await Assertions.Expect(alert503).ToBeVisibleAsync();
                await Assertions.Expect(alert503).ToHaveAttributeAsync("data-pdf-http-status", "503");
                await Assertions.Expect(alert503).ToHaveAttributeAsync("data-pdf-error-code", ApiContractConstants.ErrorCodes.ReportRendererBusy);
                await Assertions.Expect(alert503.Locator("[role='alert']")).ToContainTextAsync("503 Report renderer busy");
                tracker.AssertClean();
            }
            finally
            {
                barrierRenderer.Release.TrySetResult();
                using var holderResponse = await holderTask.WaitAsync(WaitTimeout);
                Assert.Equal(HttpStatusCode.OK, holderResponse.StatusCode);
            }
        }
    }

    [Fact]
    public async Task Persistence_unavailable_network_abort_and_malformed_responses_render_alerts_and_never_download()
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
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: true);
        var downloadEvents = 0;
        page.Download += (_, _) =>
        {
            Interlocked.Increment(ref downloadEvents);
        };

        var scenarios = new[]
        {
            (Name: "503 persistence_unavailable", ExpectedCode: ApiContractConstants.ErrorCodes.PersistenceUnavailable, ExpectedStatus: "503", ExpectedTitle: "503 Persistence unavailable"),
            (Name: "503 malformed float status", ExpectedCode: ApiContractConstants.ErrorCodes.PersistenceUnavailable, ExpectedStatus: "503", ExpectedTitle: "503 Persistence unavailable"),
            (Name: "503 malformed overflow status", ExpectedCode: ApiContractConstants.ErrorCodes.PersistenceUnavailable, ExpectedStatus: "503", ExpectedTitle: "503 Persistence unavailable"),
            (Name: "network abort", ExpectedCode: "network_error", ExpectedStatus: null, ExpectedTitle: "Network error"),
            (Name: "200 text/html", ExpectedCode: "invalid_content_type", ExpectedStatus: "200", ExpectedTitle: "200 Unexpected response type"),
            (Name: "200 empty pdf", ExpectedCode: "empty_pdf", ExpectedStatus: "200", ExpectedTitle: "200 Empty PDF response"),
            (Name: "200 invalid signature", ExpectedCode: "invalid_pdf_signature", ExpectedStatus: "200", ExpectedTitle: "200 Invalid PDF document")
        };

        var currentScenario = string.Empty;
        await page.RouteAsync("**/api/v1/jobs/*/report.pdf", async route =>
        {
            switch (currentScenario)
            {
                case "503 persistence_unavailable":
                    var problem = ApiProblemDetailsMapper.CreatePersistenceUnavailable(instance: $"/api/v1/jobs/{seed.Job.JobId:D}/report.pdf");
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 503,
                        ContentType = "application/problem+json",
                        Body = JsonSerializer.Serialize(problem, ApiJsonSerialization.StrictOptions)
                    });
                    break;
                case "503 malformed float status":
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 503,
                        ContentType = "application/problem+json",
                        Body = "{\"title\":\"Persistence unavailable\",\"status\":503.5,\"detail\":\"Malformed floating status.\",\"errorCode\":\"persistence_unavailable\"}"
                    });
                    break;
                case "503 malformed overflow status":
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 503,
                        ContentType = "application/problem+json",
                        Body = "{\"title\":\"Persistence unavailable\",\"status\":2147483648,\"detail\":\"Overflowing status.\",\"errorCode\":\"persistence_unavailable\"}"
                    });
                    break;
                case "network abort":
                    await route.AbortAsync("failed");
                    break;
                case "200 text/html":
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 200,
                        ContentType = "text/html; charset=utf-8",
                        Body = "<html><body><script>window.__htmlErrorInjected=true;</script>Error</body></html>"
                    });
                    break;
                case "200 empty pdf":
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 200,
                        ContentType = CutSheetPdfDocument.PdfContentType,
                        BodyBytes = []
                    });
                    break;
                case "200 invalid signature":
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 200,
                        ContentType = CutSheetPdfDocument.PdfContentType,
                        BodyBytes = "NOT-A-PDF-HEADER"u8.ToArray()
                    });
                    break;
                default:
                    await route.ContinueAsync();
                    break;
            }
        });

        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));

        foreach (var scenario in scenarios)
        {
            currentScenario = scenario.Name;
            await page.Locator("[data-pdf-download-button='true']").ClickAsync();

            var alert = page.Locator("[data-pdf-download-status='error']");
            await Assertions.Expect(alert).ToBeVisibleAsync();
            await Assertions.Expect(alert).ToHaveAttributeAsync("data-pdf-error-code", scenario.ExpectedCode);
            if (scenario.ExpectedStatus is not null)
            {
                await Assertions.Expect(alert).ToHaveAttributeAsync("data-pdf-http-status", scenario.ExpectedStatus);
            }

            await Assertions.Expect(alert.Locator("[role='alert']")).ToContainTextAsync(scenario.ExpectedTitle);
            Assert.Equal(0, await page.Locator("[data-pdf-download-status='downloaded']").CountAsync());

            // Dismiss alert via keyboard and confirm focus returns to the PDF download button.
            var dismissButton = alert.Locator(".cds--inline-notification__close-button");
            await dismissButton.FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Assertions.Expect(alert).ToHaveCountAsync(0);
            await Assertions.Expect(page.Locator("[data-pdf-download-button='true']")).ToBeFocusedAsync();
        }

        var htmlInjected = await page.EvaluateAsync<bool>("() => Boolean(window.__htmlErrorInjected)");
        Assert.False(htmlInjected, "HTML error response must never be injected into the DOM.");
        Assert.Equal(0, Volatile.Read(ref downloadEvents));
        tracker.AssertClean();
    }

    [Fact]
    public async Task Refresh_status_aborts_in_flight_pdf_download_and_allows_subsequent_download()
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
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: false);
        var downloadEvents = 0;
        page.Download += (_, _) =>
        {
            Interlocked.Increment(ref downloadEvents);
        };

        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));

        // Wrap window.fetch so the first PDF download blocks until its AbortSignal fires; subsequent fetches use the real Kestrel server.
        await page.EvaluateAsync("""
            () => {
                window.__pdfFetchCount = 0;
                window.__firstPdfFetchStarted = false;
                window.__firstPdfFetchAborted = false;
                const originalFetch = window.fetch.bind(window);
                window.fetch = (input, init) => {
                    const url = typeof input === "string" ? input : input?.url ?? "";
                    if (url.includes("/report.pdf")) {
                        window.__pdfFetchCount += 1;
                        if (window.__pdfFetchCount === 1) {
                            window.__firstPdfFetchStarted = true;
                            return new Promise((resolve, reject) => {
                                const onAbort = () => {
                                    window.__firstPdfFetchAborted = true;
                                    reject(new DOMException("Aborted", "AbortError"));
                                };
                                if (init?.signal?.aborted) {
                                    onAbort();
                                    return;
                                }

                                init?.signal?.addEventListener("abort", onAbort, { once: true });
                            });
                        }
                    }

                    return originalFetch(input, init);
                };
            }
            """);

        await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        await page.WaitForFunctionAsync("() => window.__firstPdfFetchStarted === true");
        await Assertions.Expect(page.Locator("[data-pdf-download='true']")).ToHaveAttributeAsync("data-downloading", "true");

        // Refreshing status disposes the active JobPdfDownloadButton and must abort its in-flight fetch.
        await page.Locator("[data-refresh-status='true']").ClickAsync();
        await page.WaitForFunctionAsync("() => window.__firstPdfFetchAborted === true");
        await Assertions.Expect(page.Locator("[data-pdf-download='true']")).ToHaveAttributeAsync("data-downloading", "false");
        await Assertions.Expect(page.Locator("[data-pdf-download-button='true']")).ToBeEnabledAsync();
        Assert.Equal(0, Volatile.Read(ref downloadEvents));

        // Subsequent download on the replacement button succeeds against the real Kestrel endpoint.
        var download = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("[data-pdf-download-button='true']").ClickAsync();
        });
        Assert.Equal($"cut-sheet-{seed.Job.JobId:D}.pdf", download.SuggestedFilename);
        AssertStartsWithPdfHeader(await ReadDownloadBytesAsync(download));
        Assert.Equal(2, await page.EvaluateAsync<int>("() => window.__pdfFetchCount"));
        Assert.Equal(1, Volatile.Read(ref downloadEvents));

        tracker.AssertClean();
    }

    [Fact]
    public async Task Stalled_pdf_fetch_and_body_reads_time_out_cleanly_via_abort_controller()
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
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: true);

        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));

        var jobIdText = seed.Job.JobId.ToString("D");

        // 1) Stalled headers/fetch times out at bounded deadline.
        var fetchResult = await page.EvaluateAsync<JsonElement>(
            """
            async (jobId) => {
                const originalFetch = window.fetch;
                window.fetch = (input, init) => new Promise((resolve, reject) => {
                    init?.signal?.addEventListener("abort", () => {
                        reject(new DOMException("Aborted", "AbortError"));
                    });
                });
                try {
                    const mod = await import("/Components/Jobs/JobPdfDownloadButton.razor.js");
                    return await mod.downloadJobReportPdf(jobId, 120);
                } finally {
                    window.fetch = originalFetch;
                }
            }
            """,
            jobIdText);

        Assert.False(fetchResult.GetProperty("ok").GetBoolean());
        Assert.Equal(504, fetchResult.GetProperty("status").GetInt32());
        Assert.Equal("download_timeout", fetchResult.GetProperty("errorCode").GetString());

        // 2) Headers received (200 application/pdf) but response.blob() stalls -> times out at bounded deadline.
        var blobResult = await page.EvaluateAsync<JsonElement>(
            """
            async (jobId) => {
                const originalFetch = window.fetch;
                window.fetch = (input, init) => Promise.resolve({
                    ok: true,
                    status: 200,
                    statusText: "OK",
                    headers: new Headers({ "content-type": "application/pdf" }),
                    blob: () => new Promise((resolve, reject) => {
                        init?.signal?.addEventListener("abort", () => {
                            reject(new DOMException("Aborted", "AbortError"));
                        });
                    })
                });
                try {
                    const mod = await import("/Components/Jobs/JobPdfDownloadButton.razor.js");
                    return await mod.downloadJobReportPdf(jobId, 120);
                } finally {
                    window.fetch = originalFetch;
                }
            }
            """,
            jobIdText);

        Assert.False(blobResult.GetProperty("ok").GetBoolean());
        Assert.Equal(504, blobResult.GetProperty("status").GetInt32());
        Assert.Equal("download_timeout", blobResult.GetProperty("errorCode").GetString());

        // 3) Non-OK headers received but response.text() stalls -> times out at bounded deadline.
        var textResult = await page.EvaluateAsync<JsonElement>(
            """
            async (jobId) => {
                const originalFetch = window.fetch;
                window.fetch = (input, init) => Promise.resolve({
                    ok: false,
                    status: 500,
                    statusText: "Internal Server Error",
                    headers: new Headers({ "content-type": "application/problem+json" }),
                    text: () => new Promise((resolve, reject) => {
                        init?.signal?.addEventListener("abort", () => {
                            reject(new DOMException("Aborted", "AbortError"));
                        });
                    })
                });
                try {
                    const mod = await import("/Components/Jobs/JobPdfDownloadButton.razor.js");
                    return await mod.downloadJobReportPdf(jobId, 120);
                } finally {
                    window.fetch = originalFetch;
                }
            }
            """,
            jobIdText);

        Assert.False(textResult.GetProperty("ok").GetBoolean());
        Assert.Equal(504, textResult.GetProperty("status").GetInt32());
        Assert.Equal("download_timeout", textResult.GetProperty("errorCode").GetString());

        tracker.AssertClean();
    }

    [Fact]
    public async Task Pdf_download_button_reflows_at_320px_and_passes_axe_wcag21_aa()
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
            ViewportSize = new ViewportSize { Width = 320, Height = 640 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, host.BaseUrl, allowReportFailures: false);

        await OpenJobDetailAsync(page, host.BaseUrl, seed.Job.JobId.ToString("D"));
        await AssertNoHorizontalOverflowAsync(page, "/jobs/{id} (320px before download)");
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (320px with PDF button)");

        var button = page.Locator("[data-pdf-download-button='true']");
        await button.FocusAsync();
        var download = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Keyboard.PressAsync("Enter");
        });
        Assert.Equal($"cut-sheet-{seed.Job.JobId:D}.pdf", download.SuggestedFilename);
        AssertStartsWithPdfHeader(await ReadDownloadBytesAsync(download));

        await Assertions.Expect(page.Locator("[data-pdf-download-status='downloaded']")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync(page, "/jobs/{id} (320px after download)");
        await AssertNoAxeViolationsAsync(page, "/jobs/{id} (320px after PDF download)");

        tracker.AssertClean();
    }

    private static HostedWebInstance StartKestrelHost(
        string connectionString,
        IReadOnlyDictionary<string, string?>? configOverrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new RealKestrelFactory(connectionString, configOverrides, configureServices);
        var baseUrl = factory.StartAndGetBaseUrl();
        return new HostedWebInstance(factory, baseUrl);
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

    private static async Task<byte[]> ReadDownloadBytesAsync(IDownload download)
    {
        await using var stream = await download.CreateReadStreamAsync();
        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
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

    private static async Task AssertNoHorizontalOverflowAsync(IPage page, string label)
    {
        var metrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);
        Assert.True(
            metrics["scrollWidth"] <= metrics["clientWidth"] + 1,
            $"{label} overflows horizontally ({metrics["scrollWidth"]:F1} > {metrics["clientWidth"]:F1}).");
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

    private static RequestTracker AttachTracking(IPage page, string allowedOrigin, bool allowReportFailures)
    {
        var tracker = new RequestTracker(allowedOrigin, allowReportFailures);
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
                tracker.RecordConsoleError(message.Text, message.Location);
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
        private readonly string _connectionString;
        private readonly IReadOnlyDictionary<string, string?>? _configOverrides;
        private readonly Action<IServiceCollection>? _configureServices;
        private IHost? _kestrelHost;

        public RealKestrelFactory(
            string connectionString,
            IReadOnlyDictionary<string, string?>? configOverrides,
            Action<IServiceCollection>? configureServices)
        {
            _connectionString = connectionString;
            _configOverrides = configOverrides;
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
                var settings = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CuttingOptimizer"] = _connectionString,
                    ["TrustedOwnership:OwnerId"] = PersistedJobSeedBuilder.DefaultOwner
                };

                if (_configOverrides is not null)
                {
                    foreach (var pair in _configOverrides)
                    {
                        settings[pair.Key] = pair.Value;
                    }
                }

                config.AddInMemoryCollection(settings);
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

    private sealed class SlowCooperativePdfRenderer : ICutSheetPdfRenderer
    {
        private readonly TimeSpan _delay;

        public SlowCooperativePdfRenderer(TimeSpan delay)
        {
            _delay = delay;
        }

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            var deadline = DateTime.UtcNow + _delay;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Thread.Sleep(10);
            }

            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }

    private sealed class BarrierPdfRenderer : ICutSheetPdfRenderer
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CutSheetPdfDocument Render(CutSheetReportModel report, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            Release.Task.Wait(cancellationToken);
            return new CutSheetPdfDocument(
                "%PDF-1.4\n%%EOF\n"u8.ToArray(),
                CutSheetPdfDocument.BuildSuggestedFileName(report.JobId),
                1);
        }
    }

    private sealed class RequestTracker
    {
        private readonly Uri _allowedOrigin;
        private readonly bool _allowReportFailures;

        public RequestTracker(string allowedOrigin, bool allowReportFailures)
        {
            _allowedOrigin = new Uri(allowedOrigin);
            _allowReportFailures = allowReportFailures;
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
                if (_allowReportFailures && IsReportPdfUrl(url))
                {
                    return;
                }

                FailedAssets.Add($"{status} {url}");
            }
        }

        public void RecordConsoleError(string text, string? location)
        {
            if (_allowReportFailures && IsExpectedFetchErrorConsoleMessage(text, location))
            {
                return;
            }

            ConsoleErrors.Add($"{text} ({location})");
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

        private static bool IsReportPdfUrl(string url)
        {
            return url.Contains("/api/v1/jobs/", StringComparison.OrdinalIgnoreCase)
                && url.EndsWith("/report.pdf", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsExpectedFetchErrorConsoleMessage(string text, string? location)
        {
            if (text.StartsWith("Failed to load resource:", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(location))
                {
                    return true;
                }

                // Playwright formats console locations as "<url>:<line>:<col>" (e.g. ".../report.pdf:0:0").
                var normalizedLocation = System.Text.RegularExpressions.Regex.Replace(location, @":\d+:\d+$", string.Empty);
                return IsReportPdfUrl(normalizedLocation);
            }

            return false;
        }
    }
}
