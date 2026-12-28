using System.Text;
using CuttingOptimizer.Application.Configuration;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Trait("Category", "Browser")]
public sealed class SettingsFileActionsBrowserTests : IClassFixture<KestrelWebHostFixture>
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

    private const string V1MinimalJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "6000",
          "bladeWidth": "3.2",
          "kerfAccountingMode": "ActualCut",
          "minReusableRemnant": "150"
        }
        """;

    private const string V2CanonicalJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "6000",
          "bladeWidth": "3.2",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "RequireFullKerf",
          "startTrim": "0",
          "endTrim": "0",
          "minReusableRemnant": "150",
          "objective": "BarsThenWaste"
        }
        """;

    private readonly KestrelWebHostFixture _fixture;

    public SettingsFileActionsBrowserTests(KestrelWebHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Exact_1_mib_valid_settings_file_imports_over_default_signalr_limits_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        Assert.True(await page.Locator("#settings-export-button").IsDisabledAsync());

        var exactPayload = BuildPaddedUtf8(V1MinimalJson, PortableSettingsConstants.MaxFileSizeBytes);
        await UploadBytesAsync(page, "exact-1mib.json", exactPayload);

        await WaitForFileStatusAsync(page, "imported");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
        await ExpectValueAsync(page, "#settings-unit", "mm");
        await ExpectValueAsync(page, "#settings-stock-length", "6000");
        await ExpectValueAsync(page, "#settings-blade-width", "3.2");
        await ExpectValueAsync(page, "#settings-kerf-accounting-mode", "ActualCut");
        await ExpectValueAsync(page, "#settings-actual-cut-boundary-policy", "RequireFullKerf");
        await ExpectValueAsync(page, "#settings-start-trim", "0");
        await ExpectValueAsync(page, "#settings-end-trim", "0");
        await ExpectValueAsync(page, "#settings-min-reusable-remnant", "150");
        await ExpectValueAsync(page, "#settings-objective", "BarsThenWaste");
        await ExpectValueAsync(page, "#settings-requested-evaluations", string.Empty);
        await ExpectValueAsync(page, "#settings-requested-execution-time", string.Empty);
        Assert.False(await page.Locator("#settings-export-button").IsDisabledAsync());

        var notificationText = await page.Locator(".saveit-settings-file-feedback").InnerTextAsync();
        Assert.Contains("exact-1mib.json", notificationText, StringComparison.Ordinal);
        Assert.Contains("1,048,576", notificationText, StringComparison.Ordinal);

        await AssertNoAxeViolationsAsync(page, "Settings file actions (1 MiB imported)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Oversized_1_mib_plus_1_byte_file_is_rejected_without_changing_active_draft()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await PopulateActiveValidCmDraftAsync(page);
        var revisionBefore = await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision");

        var overCapPayload = BuildPaddedUtf8(V1MinimalJson, PortableSettingsConstants.MaxFileSizeBytes + 1);
        await UploadBytesAsync(page, "over-cap.json", overCapPayload);

        await WaitForFileStatusAsync(page, "error");
        var feedback = page.Locator(".saveit-settings-file-feedback");
        Assert.Equal("alert", await feedback.Locator(".cds--inline-notification").GetAttributeAsync("role"));
        var text = await feedback.InnerTextAsync();
        Assert.Contains(PortableSettingsErrorCodes.PayloadTooLarge, text, StringComparison.Ordinal);
        Assert.Contains("1,048,577", text, StringComparison.Ordinal);
        Assert.Contains("not changed", text, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(revisionBefore, await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision"));
        await AssertActiveCmDraftUnchangedAsync(page);
        await AssertNoAxeViolationsAsync(page, "Settings file actions (oversized error)");
        tracker.AssertClean();
    }

    [Theory]
    [InlineData("future-version.json", "{\"schemaVersion\":2,\"format\":\"cutting-optimizer-settings\",\"unit\":\"mm\",\"stockLength\":\"6000\",\"bladeWidth\":\"3\",\"kerfAccountingMode\":\"ActualCut\",\"minReusableRemnant\":\"150\"}", PortableSettingsErrorCodes.UnsupportedSchemaVersion)]
    [InlineData("string-version.json", "{\"schemaVersion\":\"1\",\"format\":\"cutting-optimizer-settings\",\"unit\":\"mm\",\"stockLength\":\"6000\",\"bladeWidth\":\"3\",\"kerfAccountingMode\":\"ActualCut\",\"minReusableRemnant\":\"150\"}", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("incompatible-policy.json", "{\"schemaVersion\":1,\"format\":\"cutting-optimizer-settings\",\"unit\":\"mm\",\"stockLength\":\"6000\",\"bladeWidth\":\"3\",\"kerfAccountingMode\":\"ConservativePerPiece\",\"actualCutBoundaryPolicy\":\"AllowPartialKerfAtStockEnd\",\"minReusableRemnant\":\"150\"}", PortableSettingsErrorCodes.IncompatiblePolicy)]
    [InlineData("off-grid-precision.json", "{\"schemaVersion\":1,\"format\":\"cutting-optimizer-settings\",\"unit\":\"mm\",\"stockLength\":\"6000\",\"bladeWidth\":\"0.001\",\"kerfAccountingMode\":\"ActualCut\",\"minReusableRemnant\":\"150\"}", PortableSettingsErrorCodes.InvalidLengthPrecision)]
    [InlineData("excluded-fields.json", "{\"schemaVersion\":1,\"format\":\"cutting-optimizer-settings\",\"unit\":\"mm\",\"stockLength\":\"6000\",\"bladeWidth\":\"3\",\"kerfAccountingMode\":\"ActualCut\",\"minReusableRemnant\":\"150\",\"ownerId\":\"client-override\",\"maximumDemandRows\":5000,\"demand\":[]}", PortableSettingsErrorCodes.UnknownProperty)]
    public async Task Invalid_settings_file_is_rejected_without_changing_active_draft(
        string fileName,
        string jsonPayload,
        string expectedErrorCode)
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await PopulateActiveValidCmDraftAsync(page);
        var revisionBefore = await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision");

        await UploadBytesAsync(page, fileName, Encoding.UTF8.GetBytes(jsonPayload));

        await WaitForFileStatusAsync(page, "error");
        var text = await page.Locator(".saveit-settings-file-feedback").InnerTextAsync();
        Assert.Contains(expectedErrorCode, text, StringComparison.Ordinal);
        Assert.Contains("not changed", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(revisionBefore, await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision"));
        await AssertActiveCmDraftUnchangedAsync(page);

        tracker.AssertClean();
    }

    [Fact]
    public async Task Utf8_bom_file_is_rejected_without_changing_active_draft()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await PopulateActiveValidCmDraftAsync(page);
        var revisionBefore = await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision");

        var jsonBytes = Encoding.UTF8.GetBytes(V1MinimalJson);
        var bomPayload = new byte[3 + jsonBytes.Length];
        bomPayload[0] = 0xEF;
        bomPayload[1] = 0xBB;
        bomPayload[2] = 0xBF;
        jsonBytes.CopyTo(bomPayload, 3);

        await UploadBytesAsync(page, "bom.json", bomPayload);

        await WaitForFileStatusAsync(page, "error");
        var text = await page.Locator(".saveit-settings-file-feedback").InnerTextAsync();
        Assert.Contains(PortableSettingsErrorCodes.InvalidJson, text, StringComparison.Ordinal);
        Assert.Contains("not changed", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(revisionBefore, await page.Locator(".saveit-settings-root").GetAttributeAsync("data-input-revision"));
        await AssertActiveCmDraftUnchangedAsync(page);

        tracker.AssertClean();
    }

    [Fact]
    public async Task Canonical_export_downloads_valid_json_excluding_non_settings_and_round_trips()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
            AcceptDownloads = true
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await UploadBytesAsync(page, "minimal-mm.json", Encoding.UTF8.GetBytes(V1MinimalJson));
        await WaitForFileStatusAsync(page, "imported");

        var download = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("#settings-export-button").ClickAsync();
        });
        await WaitForFileStatusAsync(page, "exported");
        Assert.Equal("cutting-optimizer-settings.json", download.SuggestedFilename);

        var downloadedBytes = await ReadDownloadBytesAsync(download);
        Assert.False(downloadedBytes.Length >= 3 && downloadedBytes[0] == 0xEF && downloadedBytes[1] == 0xBB && downloadedBytes[2] == 0xBF);
        var downloadedText = Encoding.UTF8.GetString(downloadedBytes);
        Assert.DoesNotContain("\r\n", downloadedText, StringComparison.Ordinal);
        Assert.Equal(NormalizeLf(V2CanonicalJson), downloadedText);

        foreach (var excludedKey in new[]
        {
            "\"requestedLimits\"",
            "\"demand\"",
            "\"material\"",
            "\"profile\"",
            "\"sample\"",
            "\"results\"",
            "\"bars\"",
            "\"jobId\"",
            "\"ownerId\"",
            "\"provider\"",
            "\"maximumDemandRows\"",
            "\"maximumExpandedPieces\"",
            "\"maximumCandidateEvaluations\"",
            "\"maximumExecutionTime\""
        })
        {
            Assert.DoesNotContain(excludedKey, downloadedText, StringComparison.Ordinal);
        }

        await page.Locator("#settings-reset-button").ClickAsync();
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "false");
        Assert.True(await page.Locator("#settings-export-button").IsDisabledAsync());

        await UploadBytesAsync(page, download.SuggestedFilename, downloadedBytes);
        await WaitForFileStatusAsync(page, "imported");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
        await ExpectValueAsync(page, "#settings-unit", "mm");
        await ExpectValueAsync(page, "#settings-stock-length", "6000");
        await ExpectValueAsync(page, "#settings-blade-width", "3.2");
        await ExpectValueAsync(page, "#settings-min-reusable-remnant", "150");
        await ExpectValueAsync(page, "#settings-actual-cut-boundary-policy", "RequireFullKerf");
        await ExpectValueAsync(page, "#settings-objective", "BarsThenWaste");

        // Second round-trip with cm units, partial kerf, trims, waste-first, and explicit requestedLimits.
        await PopulateActiveValidCmDraftAsync(page);
        var cmDownload = await page.RunAndWaitForDownloadAsync(async () =>
        {
            await page.Locator("#settings-export-button").ClickAsync();
        });
        var cmBytes = await ReadDownloadBytesAsync(cmDownload);
        var cmJson = Encoding.UTF8.GetString(cmBytes);
        Assert.Contains("\"unit\": \"cm\"", cmJson, StringComparison.Ordinal);
        Assert.Contains("\"requestedLimits\": {", cmJson, StringComparison.Ordinal);
        Assert.Contains("\"candidateEvaluations\": 50000", cmJson, StringComparison.Ordinal);
        Assert.Contains("\"executionTime\": \"00:00:04\"", cmJson, StringComparison.Ordinal);

        await page.Locator("#settings-reset-button").ClickAsync();
        await UploadBytesAsync(page, cmDownload.SuggestedFilename, cmBytes);
        await WaitForFileStatusAsync(page, "imported");
        await AssertActiveCmDraftUnchangedAsync(page);

        await AssertNoAxeViolationsAsync(page, "Settings file actions (exported & re-imported)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Same_filename_can_be_reimported_after_reset()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        var payload = Encoding.UTF8.GetBytes(V1MinimalJson);

        await UploadBytesAsync(page, "repeatable.json", payload);
        await WaitForFileStatusAsync(page, "imported");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");

        await page.Locator("#settings-reset-button").ClickAsync();
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "false");

        await UploadBytesAsync(page, "repeatable.json", payload);
        await WaitForFileStatusAsync(page, "imported");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
        await ExpectValueAsync(page, "#settings-stock-length", "6000");

        tracker.AssertClean();
    }

    [Theory]
    [InlineData(320, 640, "320px")]
    [InlineData(375, 812, "375px")]
    public async Task File_actions_and_error_banner_reflow_without_overflow_and_pass_a11y(
        int width,
        int height,
        string label)
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = height }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await UploadBytesAsync(
            page,
            "very-long-invalid-settings-file-name-for-reflow-verification.json",
            Encoding.UTF8.GetBytes("{\"schemaVersion\":2,\"format\":\"cutting-optimizer-settings\",\"unit\":\"mm\",\"stockLength\":\"6000\",\"bladeWidth\":\"3\",\"kerfAccountingMode\":\"ActualCut\",\"minReusableRemnant\":\"150\"}"));
        await WaitForFileStatusAsync(page, "error");

        var metrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);
        Assert.True(
            metrics["scrollWidth"] <= metrics["clientWidth"] + 1,
            $"Settings file actions overflow horizontally at {label} ({metrics["scrollWidth"]:F1} > {metrics["clientWidth"]:F1}).");

        await AssertNoAxeViolationsAsync(page, $"Settings file actions ({label})");
        tracker.AssertClean();
    }

    [Fact]
    public async Task File_actions_support_keyboard_tab_navigation_and_visible_focus_indicators()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await PopulateActiveValidCmDraftAsync(page);

        await page.Locator("#settings-reset-button").FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        Assert.Equal("settings-import-file", await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));

        var importHasVisibleFocus = await page.EvaluateAsync<bool>("""
            () => {
                const label = document.querySelector('.saveit-settings-file-label');
                if (!label) return false;
                const style = window.getComputedStyle(label);
                return style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 1;
            }
            """);
        Assert.True(importHasVisibleFocus, "Expected visible focus indicator on the Import settings label.");
        Assert.Equal("settings-file-helper", await page.Locator("#settings-import-file").GetAttributeAsync("aria-describedby"));

        await page.Keyboard.PressAsync("Tab");
        Assert.Equal("settings-export-button", await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));
        var exportHasVisibleFocus = await page.EvaluateAsync<bool>("""
            () => {
                const style = window.getComputedStyle(document.activeElement);
                const hasOutline = style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 1;
                const hasBoxShadowRing = style.boxShadow !== 'none' && style.boxShadow.includes('inset');
                return hasOutline || hasBoxShadowRing;
            }
            """);
        Assert.True(exportHasVisibleFocus, "Expected visible focus indicator (outline or Carbon inset box-shadow ring) on #settings-export-button.");

        await AssertNoAxeViolationsAsync(page, "Settings file actions (keyboard focus)");
        tracker.AssertClean();
    }

    [Theory]
    [InlineData(V1MinimalJson, "imported")]
    [InlineData("{", "error")]
    public async Task Import_restores_lost_focus_without_overriding_a_deliberate_focus_move(
        string jsonPayload,
        string expectedStatus)
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await PopulateActiveValidCmDraftAsync(page);
        var payload = Encoding.UTF8.GetBytes(jsonPayload);

        await page.Locator("#settings-import-file").FocusAsync();
        await UploadBytesAsync(page, "focus.json", payload);
        await WaitForFileStatusAsync(page, expectedStatus);
        await ExpectFocusedAsync(page, "settings-import-file");
        await page.Keyboard.PressAsync("Tab");
        await ExpectFocusedAsync(page, "settings-export-button");

        await page.GetByLabel("Dismiss settings file message").ClickAsync();
        await page.Locator(".saveit-settings-file-feedback").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await page.Locator("#settings-stock-length").FocusAsync();
        await UploadBytesAsync(page, "focus.json", payload);
        await WaitForFileStatusAsync(page, expectedStatus);

        await AssertStockLengthKeepsFocusAsync(page);

        tracker.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_restores_lost_focus_without_overriding_a_deliberate_focus_move(bool moveFocus)
    {
        await using var context = await _fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);
        var releaseModule = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/SettingsFileActions*.razor.js", async route =>
        {
            await releaseModule.Task;
            await route.ContinueAsync();
        });

        await OpenSettingsPageAsync(page);
        await PopulateActiveValidCmDraftAsync(page);

        await page.Locator("#settings-export-button").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#settings-export-button")).ToBeDisabledAsync();
        await page.WaitForFunctionAsync("() => document.activeElement === document.body");
        if (moveFocus)
        {
            await page.Locator("#settings-stock-length").FocusAsync();
        }

        releaseModule.SetResult();
        await WaitForFileStatusAsync(page, "exported");

        if (moveFocus)
        {
            await AssertStockLengthKeepsFocusAsync(page);
        }
        else
        {
            await ExpectFocusedAsync(page, "settings-export-button");
        }

        tracker.AssertClean();
    }

    private async Task OpenSettingsPageAsync(IPage page)
    {
        var response = await page.GotoAsync($"{_fixture.WebBaseUrl}/settings", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await page.Locator(".saveit-settings-root[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
    }

    private static async Task PopulateActiveValidCmDraftAsync(IPage page)
    {
        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await page.Locator("#settings-stock-length").FillAsync("300");
        await page.Locator("#settings-blade-width").FillAsync("0.3");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("AllowPartialKerfAtStockEnd");
        await page.Locator("#settings-start-trim").FillAsync("1.5");
        await page.Locator("#settings-end-trim").FillAsync("2");
        await page.Locator("#settings-min-reusable-remnant").FillAsync("15");
        await page.Locator("#settings-objective").SelectOptionAsync("WasteThenBars");
        await page.Locator("#settings-requested-evaluations").FillAsync("50000");
        await page.Locator("#settings-requested-execution-time").FillAsync("00:00:04");

        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
    }

    private static async Task AssertActiveCmDraftUnchangedAsync(IPage page)
    {
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
        await ExpectValueAsync(page, "#settings-unit", "cm");
        await ExpectValueAsync(page, "#settings-stock-length", "300");
        await ExpectValueAsync(page, "#settings-blade-width", "0.3");
        await ExpectValueAsync(page, "#settings-kerf-accounting-mode", "ActualCut");
        await ExpectValueAsync(page, "#settings-actual-cut-boundary-policy", "AllowPartialKerfAtStockEnd");
        await ExpectValueAsync(page, "#settings-start-trim", "1.5");
        await ExpectValueAsync(page, "#settings-end-trim", "2");
        await ExpectValueAsync(page, "#settings-min-reusable-remnant", "15");
        await ExpectValueAsync(page, "#settings-objective", "WasteThenBars");
        await ExpectValueAsync(page, "#settings-requested-evaluations", "50000");
        await ExpectValueAsync(page, "#settings-requested-execution-time", "00:00:04");
    }

    private static async Task UploadBytesAsync(IPage page, string fileName, byte[] bytes)
    {
        await page.Locator("#settings-import-file").SetInputFilesAsync(new FilePayload
        {
            Name = fileName,
            MimeType = "application/json",
            Buffer = bytes
        });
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

    private static async Task<byte[]> ReadDownloadBytesAsync(IDownload download)
    {
        var path = await download.PathAsync();
        Assert.False(string.IsNullOrWhiteSpace(path), "Expected Playwright download path.");
        return await File.ReadAllBytesAsync(path!);
    }

    private static byte[] BuildPaddedUtf8(string json, int totalBytes)
    {
        var content = Encoding.UTF8.GetBytes(json);
        Assert.True(content.Length <= totalBytes);
        var buffer = new byte[totalBytes];
        Array.Fill(buffer, (byte)' ');
        content.CopyTo(buffer, 0);
        return buffer;
    }

    private static string NormalizeLf(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static async Task ExpectAttrAsync(IPage page, string selector, string attribute, string expected)
    {
        await page.WaitForFunctionAsync(
            "([sel, attr, exp]) => (document.querySelector(sel)?.getAttribute(attr) ?? '') === exp",
            new[] { selector, attribute, expected },
            new PageWaitForFunctionOptions { Timeout = 5000 });
    }

    private static async Task ExpectValueAsync(IPage page, string selector, string expected)
    {
        await page.WaitForFunctionAsync(
            "([sel, exp]) => (document.querySelector(sel)?.value ?? '') === exp",
            new[] { selector, expected },
            new PageWaitForFunctionOptions { Timeout = 5000 });
    }

    private static async Task ExpectFocusedAsync(IPage page, string elementId)
    {
        await Assertions.Expect(page.Locator($"#{elementId}")).ToBeFocusedAsync();
    }

    private static async Task AssertStockLengthKeepsFocusAsync(IPage page)
    {
        // A later server round trip proves the pending focus call has already run.
        var root = page.Locator(".saveit-settings-root");
        var revision = await root.GetAttributeAsync("data-input-revision");
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.TypeAsync("0");
        await Assertions.Expect(root).Not.ToHaveAttributeAsync("data-input-revision", revision!);
        await ExpectFocusedAsync(page, "settings-stock-length");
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
