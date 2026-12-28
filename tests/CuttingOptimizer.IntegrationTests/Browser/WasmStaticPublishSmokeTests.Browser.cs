using System.Collections.Concurrent;
using System.Text.Json;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using UglyToad.PdfPig;
using static Microsoft.Playwright.Assertions;

namespace CuttingOptimizer.IntegrationTests;

public partial class WasmStaticPublishSmokeTests
{
    [Theory]
    [Trait("Category", "Browser")]
    [InlineData("/")]
    [InlineData("/saveIt/")]
    public async Task Published_workspace_runs_locally_on_Pages_including_deep_link_reloads(string baseHref)
    {
        var publishDir = CreateTempPublishDirectory();
        try
        {
            await PublishWasmAsync(FindRepositoryRoot(), publishDir, baseHref == "/" ? null : baseHref);
            var wwwroot = Path.Combine(publishDir, "wwwroot");
            AssertBundleLayout(wwwroot, baseHref);

            var pathBase = baseHref.TrimEnd('/');
            await using var host = await StartStaticHostAsync(wwwroot, pathBase, useKestrel: true);
            using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
            await AssertStaticHostServesBundleAsync(client, wwwroot, pathBase);

            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync();
            var site = new Uri(client.BaseAddress, baseHref);
            await VerifyRouteAsync(browser, site, "");
            await VerifyRouteAsync(browser, site, "optimize");
            await VerifyRouteAsync(browser, site, "unknown/deep-link");
        }
        finally
        {
            DeleteTempDirectory(publishDir);
        }
    }

    private static async Task VerifyRouteAsync(IBrowser browser, Uri site, string route)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var url = new Uri(site, route).AbsoluteUri;
        var expectedStatus = route.Length == 0 ? 200 : 404;
        var errors = TrackBrowserErrors(page, site, url, expectedStatus);
        var heading = route == "unknown/deep-link" ? "Not Found" : "SaveIt 1D Cutting Optimizer";
        var response = await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.Equal(expectedStatus, response?.Status);
        Assert.Empty(errors);
        await Expect(page.Locator("h1")).ToHaveTextAsync(heading, new() { Timeout = 30_000 });
        await Expect(page.Locator(".local-mode-banner")).ToContainTextAsync("Local Browser Mode");
        await AssertAccessibleAsync(page);

        if (route.Length == 0)
        {
            await page.Locator("#settings-unit").SelectOptionAsync("mm");
            var stock = page.Locator("#settings-stock-length");
            await stock.FocusAsync();
            await page.Keyboard.TypeAsync("0.001");
            await page.Keyboard.PressAsync("Tab");
            await Expect(stock).ToHaveAttributeAsync("aria-invalid", "true");
            await Expect(page.Locator("#settings-export-button")).ToBeDisabledAsync();
        }
        else if (route == "optimize")
        {
            await VerifyPreviewAndFileActionsAsync(page);
            await VerifyOptimizationAndPrintAsync(page);
            await VerifyCancellationAsync(page);
            await VerifySearchLimitsAsync(page);
            await VerifyLargeRetainedPlanAsync(page);
        }

        if (expectedStatus == 404)
        {
            var reload = await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
            Assert.Equal(404, reload?.Status);
            Assert.Equal(url, page.Url);
            await Expect(page.Locator("h1")).ToHaveTextAsync(heading, new() { Timeout = 30_000 });
            if (route == "optimize")
            {
                await Expect(page.Locator("#settings-stock-length")).ToHaveValueAsync("");
                await Expect(page.Locator("#optimization-result")).ToBeHiddenAsync();
            }
        }

        await page.CloseAsync();
        Assert.Empty(errors);
    }

    private static ConcurrentQueue<string> TrackBrowserErrors(IPage page, Uri site, string url, int expectedStatus)
    {
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) =>
        {
            errors.Enqueue(error);
        };
        page.Console += (_, message) =>
        {
            // Chromium reports the Pages fallback document itself as a failed resource.
            if (message.Type == "error" && !(expectedStatus == 404
                && (message.Location == url || message.Location.StartsWith(url + ":", StringComparison.Ordinal))
                && message.Text.StartsWith("Failed to load resource:", StringComparison.Ordinal)
                && message.Text.Contains("404", StringComparison.Ordinal)))
            {
                errors.Enqueue($"{message.Text} ({message.Location})");
            }
        };
        page.WebSocket += (_, socket) =>
        {
            errors.Enqueue($"Unexpected socket: {socket.Url}");
        };
        page.Request += (_, request) =>
        {
            var target = new Uri(request.Url);
            if (target.Scheme is "blob" or "data")
            {
                return;
            }

            if (request.Method != "GET" || !site.IsBaseOf(target)
                || target.AbsolutePath.Contains("/api/", StringComparison.OrdinalIgnoreCase)
                || target.AbsolutePath.Contains("/_blazor", StringComparison.OrdinalIgnoreCase))
            {
                errors.Enqueue($"Unexpected request: {request.Method} {request.Url}");
            }
        };
        page.RequestFailed += (_, request) =>
        {
            errors.Enqueue($"{request.Failure}: {request.Url}");
        };
        page.Response += (_, response) =>
        {
            if (response.Status >= 400 && !(response.Request.ResourceType == "document"
                && response.Url == url && response.Status == expectedStatus))
            {
                errors.Enqueue($"{response.Status}: {response.Url}");
            }
        };
        return errors;
    }

    private static async Task VerifyPreviewAndFileActionsAsync(IPage page)
    {
        var stock = page.Locator("#settings-stock-length");
        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await stock.FillAsync("100");
        await page.Locator("#settings-blade-width").FillAsync("3");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await page.Locator("#settings-min-reusable-remnant").FillAsync("10");
        await Expect(page.Locator(".saveit-balance-equation")).ToContainTextAsync("100 = 0 + 0 + 97 + 3 + 0 mm (balanced)");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ConservativePerPiece");
        await Expect(page.Locator(".saveit-preview-panel")).ToHaveAttributeAsync("data-evaluation-status", "Infeasible");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await Expect(page.Locator(".saveit-preview-panel")).ToHaveAttributeAsync("data-evaluation-status", "Feasible");

        await page.Locator("#material").FillAsync("Steel");
        await page.Locator("#profile").FillAsync("Tube");
        await page.Locator("#piece-id-0").FillAsync("Rail-A");
        await page.Locator("#demand-unit").SelectOptionAsync("mm");
        await page.Locator("#piece-length-0").FillAsync("40");
        await page.Locator("#piece-quantity-0").FillAsync("2");
        var download = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("#settings-export-button").PressAsync("Enter");
        });
        Assert.Equal("cutting-optimizer-settings.json", download.SuggestedFilename);
        var file = await download.PathAsync();
        Assert.NotNull(file);
        var bytes = await File.ReadAllBytesAsync(file);
        using var json = JsonDocument.Parse(bytes);
        Assert.Equal("100", json.RootElement.GetProperty("stockLength").GetString());
        Assert.DoesNotContain("Rail-A", json.RootElement.GetRawText());

        var length = page.Locator("#piece-length-0");
        var quantity = page.Locator("#piece-quantity-0");
        await length.FillAsync("120");
        await quantity.FillAsync("0");
        await page.Locator("#run-optimizer").ClickAsync();
        await Expect(length).ToHaveAttributeAsync("aria-invalid", "true");
        await stock.FillAsync("200");
        await Expect(length).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(quantity).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(length).ToHaveValueAsync("120");
        var upload = page.Locator("#settings-import-file");
        await upload.SetInputFilesAsync(new FilePayload
        {
            Name = "invalid.json",
            MimeType = "application/json",
            Buffer = "{"u8.ToArray()
        });
        await Expect(page.Locator(".saveit-settings-file-feedback[data-file-status='error']")).ToContainTextAsync("not changed");
        await Expect(stock).ToHaveValueAsync("200");
        await AssertAccessibleAsync(page);

        await stock.FillAsync("50");
        await length.FillAsync("80");
        await page.Locator("#run-optimizer").ClickAsync();
        await Expect(length).ToHaveAttributeAsync("aria-invalid", "true");
        await upload.SetInputFilesAsync(new FilePayload
        {
            Name = download.SuggestedFilename,
            MimeType = "application/json",
            Buffer = bytes
        });
        await Expect(page.Locator(".saveit-settings-file-feedback[data-file-status='imported']")).ToBeVisibleAsync();
        await Expect(stock).ToHaveValueAsync("100");
        await Expect(length).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(length).ToHaveValueAsync("80");
        await Expect(quantity).ToHaveAttributeAsync("aria-invalid", "true");
        await quantity.FillAsync("2");
        await Expect(page.Locator("#piece-id-0")).ToHaveValueAsync("Rail-A");
    }

    private static async Task VerifyOptimizationAndPrintAsync(IPage page)
    {
        var run = page.Locator("#run-optimizer");
        var length = page.Locator("#piece-length-0");
        await length.FillAsync("99");
        await run.ClickAsync();
        await Expect(length).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(page.Locator("#optimization-result")).ToBeHiddenAsync();
        await length.FillAsync("40");
        await page.Locator("#demand-unit").SelectOptionAsync("cm");
        await Expect(length).ToHaveValueAsync("4");
        await run.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var result = page.Locator("#optimization-result");
        await Expect(result).ToContainTextAsync("Completed");
        await Expect(result).ToContainTextAsync("OptimalityProven = false");
        var sheet = page.Locator("#cut-sheet");
        await Expect(sheet).ToContainTextAsync("Rail-A");
        await Expect(sheet).ToContainTextAsync("accounted kerf 6 mm");
        var firstPlan = await sheet.TextContentAsync();
        await run.ClickAsync();
        Assert.Equal(firstPlan, await sheet.TextContentAsync());
        await AssertAccessibleAsync(page);

        await page.EvaluateAsync("() => { window.print = () => { window.printRequested = true; }; }");
        await page.Locator("#print-sheet").PressAsync("Enter");
        await page.WaitForFunctionAsync("() => { return window.printRequested === true; }");
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(sheet).ToBeVisibleAsync();
        await Expect(run).ToBeHiddenAsync();
        await page.EmulateMediaAsync(new() { Media = Media.Screen });

        await page.Locator("#piece-quantity-0").FillAsync("40");
        await run.ClickAsync();
        await Expect(sheet).ToContainTextAsync("20 bars");
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        using var pdf = PdfDocument.Open(await page.PdfAsync(new() { Format = "A4" }));
        await page.EmulateMediaAsync(new() { Media = Media.Screen });
        Assert.True(pdf.NumberOfPages > 1);
        var printed = string.Concat(pdf.GetPages().Select(page => page.Text));
        Assert.Equal(40, printed.Split("Rail-A", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("Optimize locally", printed);
    }

    private static async Task VerifyCancellationAsync(IPage page)
    {
        var quantity = page.Locator("#piece-quantity-0");
        await quantity.FillAsync("10000");
        await Expect(page.Locator("#cut-sheet")).ToBeHiddenAsync();
        await Expect(page.Locator("#print-sheet")).ToBeHiddenAsync();

        // Wait for two animation frames while locked before cancelling, not just the initial render.
        await page.Locator("#run-optimizer").PressAsync("Enter");
        await page.WaitForFunctionAsync("""
            async () => {
                const running = () => {
                    return document.querySelector('#piece-quantity-0').matches(':disabled')
                        && document.querySelector('#cancel-optimizer')?.matches(':enabled');
                };
                if (!running()) { return false; }
                await new Promise(requestAnimationFrame);
                await new Promise(requestAnimationFrame);
                return running();
            }
            """, null, new() { Timeout = 5_000 });
        await page.Locator("#cancel-optimizer").PressAsync("Enter");
        await Expect(page.Locator("#optimization-result")).ToContainTextAsync("Cancelled");
        await Expect(page.Locator("#optimization-result")).ToContainTextAsync("OptimalityProven = false");
        await Expect(quantity).ToBeEnabledAsync();
    }

    private static async Task VerifySearchLimitsAsync(IPage page)
    {
        var evaluations = page.Locator("#settings-requested-evaluations");
        var duration = page.Locator("#settings-requested-execution-time");
        await evaluations.FillAsync("1");
        await duration.FillAsync("00:00:10");
        await page.Locator("#run-optimizer").ClickAsync();
        await Expect(page.Locator("#optimization-result")).ToContainTextAsync("WorkBudgetExhausted");
        await Expect(page.Locator("#print-sheet")).ToBeHiddenAsync();

        await evaluations.FillAsync("250000");
        await duration.FillAsync("00:00:00.001");
        await page.Locator("#run-optimizer").ClickAsync();
        await Expect(page.Locator("#optimization-result")).ToContainTextAsync("TimedOut");
        await Expect(page.Locator("#print-sheet")).ToBeHiddenAsync();
    }

    private static async Task VerifyLargeRetainedPlanAsync(IPage page)
    {
        // The first 10,000 placements and one validation exhaust the budget before best-fit.
        await page.Locator("#settings-requested-execution-time").FillAsync("00:00:10");
        await page.Locator("#settings-requested-evaluations").FillAsync("10001");
        await page.Locator("#piece-length-0").FillAsync("10");
        await page.Locator("#run-optimizer").ClickAsync();
        await Expect(page.Locator("#optimization-result")).ToContainTextAsync("WorkBudgetExhausted",
            new() { Timeout = 30_000 });
        var sheet = page.Locator("#cut-sheet");
        await Expect(sheet.Locator("article")).ToHaveCountAsync(50);
        await Expect(sheet.Locator("article").First).ToContainTextAsync("Bar 1");
        await sheet.GetByText("Next bars").ClickAsync();
        await Expect(sheet.Locator("article").First).ToContainTextAsync("Bar 51");
        await Expect(sheet.Locator("article").Last).ToContainTextAsync("Bar 100");
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(sheet.Locator("article").First).ToBeHiddenAsync();
        var print = sheet.Locator(".sheet-print pre");
        await Expect(print).ToBeVisibleAsync();
        var lines = (await print.InnerTextAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(10_000, lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            Assert.Equal($"Bar {i + 1}: Rail-A 100/0; kerf 0, scrap 0, reusable 0", lines[i].TrimEnd());
        }
        await page.EmulateMediaAsync(new() { Media = Media.Screen });
        await sheet.GetByText("Previous bars").ClickAsync();
        await Expect(sheet.Locator("article").First).ToContainTextAsync("Bar 1");
    }

    private static async Task AssertAccessibleAsync(IPage page)
    {
        var results = await page.RunAxe(new AxeRunOptions
        {
            RunOnly = new RunOnlyOptions
            {
                Type = "tag",
                Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"]
            }
        });
        Assert.Empty(results.Violations.SelectMany(static violation =>
        {
            return violation.Nodes.Select(node =>
            {
                return $"{violation.Id}: {node.Target}";
            });
        }));
    }
}
