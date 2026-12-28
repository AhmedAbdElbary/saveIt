using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Trait("Category", "Browser")]
public sealed class SettingsPreviewBrowserTests : IClassFixture<KestrelWebHostFixture>
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

    private readonly KestrelWebHostFixture _fixture;

    public SettingsPreviewBrowserTests(KestrelWebHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Initial_incomplete_state_shows_no_diagram_explicit_disclosure_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);

        var panel = page.Locator(".saveit-preview-panel");
        Assert.Equal("Incomplete", await panel.GetAttributeAsync("data-preview-status"));
        Assert.Equal("false", await panel.GetAttributeAsync("data-preview-stale"));
        Assert.Equal(1, await page.Locator("[data-diagram-unavailable='true']").CountAsync());
        Assert.Equal(0, await page.Locator("svg.saveit-bar-svg").CountAsync());

        var panelText = await panel.InnerTextAsync();
        Assert.Contains("Illustrative", panelText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not an optimization result", panelText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("excluded from settings exports", panelText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not configuration defaults", panelText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not a newly computed optimum", panelText, StringComparison.OrdinalIgnoreCase);

        await AssertNoAxeViolationsAsync(page, "Settings preview (initial incomplete)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Exact_fit_sequence_and_conservative_rejection_match_domain_and_pass_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await FillValidMmSettingsAsync(page, stock: "100", blade: "3", kerfMode: "ActualCut", minRemnant: "10");

        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-status", "Ready");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Feasible");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-stale", "false");

        Assert.Equal(1, await page.Locator(".saveit-svg-segment[data-exact-fit='true']").CountAsync());
        Assert.Equal(1, await page.Locator("[data-not-to-scale='true']").CountAsync());
        Assert.Contains("Enlarged detail (not to scale)", await page.Locator("[data-not-to-scale='true']").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("100 = 0 + 0 + 97 + 3 + 0 mm (balanced)", await page.Locator(".saveit-balance-equation").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(6, await page.Locator(".saveit-diagram-legend li").CountAsync());

        // Switching to ConservativePerPiece makes the exact-fit 49 mm piece infeasible.
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ConservativePerPiece");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Infeasible");
        Assert.Contains("Infeasible", await page.Locator(".saveit-placements-list").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not prove actual job demand is infeasible", await page.Locator(".saveit-preview-panel").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        await AssertNoAxeViolationsAsync(page, "Settings preview (exact-fit & conservative)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Near_end_100_3_99_compares_full_kerf_rejection_and_partial_overhang_callout()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await FillValidMmSettingsAsync(page, stock: "100", blade: "3", kerfMode: "ActualCut", minRemnant: "10");
        await page.Locator("#preview-sample-select").SelectOptionAsync("near-end-boundary");

        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-sample", "near-end-boundary");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Infeasible");
        await ExpectTextAsync(page, ".saveit-balance-grid", "100 mm (unused stock)");

        // Enable partial kerf at stock end -> 99 mm fits with 1 mm kerf and 2 mm blade overhang.
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("AllowPartialKerfAtStockEnd");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Feasible");
        await ExpectAttrAsync(page, ".saveit-diagram-wrapper", "data-has-overhang", "true");
        await ExpectAttrAsync(page, ".saveit-diagram-wrapper", "data-has-not-to-scale-detail", "true");
        Assert.Equal(1, await page.Locator(".saveit-svg-segment[data-overhang='true']").CountAsync());

        var detailText = await page.Locator("[data-not-to-scale='true']").InnerTextAsync();
        Assert.Contains("Enlarged detail (not to scale)", detailText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 mm", detailText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2 mm", detailText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("100 = 0 + 0 + 99 + 1 + 0 mm (balanced)", await page.Locator(".saveit-balance-equation").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        await AssertNoAxeViolationsAsync(page, "Settings preview (100/3/99 partial overhang)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Trims_remnant_threshold_zero_kerf_and_unit_switch_preserve_exact_rules()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await FillValidMmSettingsAsync(page, stock: "120", blade: "3", kerfMode: "ActualCut", minRemnant: "10");
        await page.Locator("#settings-start-trim").FillAsync("5");
        await page.Locator("#settings-end-trim").FillAsync("5");
        await page.Locator("#preview-sample-select").SelectOptionAsync("trimmed-bar");

        await ExpectTextAsync(page, ".saveit-balance-equation", "120 = 5 + 5 + 104 + 6 + 0 mm (balanced)");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Feasible");

        // Remainder threshold equality (9 mm remainder on 100 mm bar with [50, 35] and 3 mm blade).
        await page.Locator("#settings-start-trim").FillAsync("0");
        await page.Locator("#settings-end-trim").FillAsync("0");
        await page.Locator("#settings-stock-length").FillAsync("100");
        await page.Locator("#preview-sample-select").SelectOptionAsync("remainder-threshold");
        await page.Locator("#settings-min-reusable-remnant").FillAsync("9");
        await ExpectTextAsync(page, ".saveit-balance-grid", "9 mm (reusable remnant)");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Feasible");
        Assert.Equal(1, await page.Locator(".saveit-svg-segment[data-segment-type='ReusableRemnant']").CountAsync());

        await page.Locator("#settings-min-reusable-remnant").FillAsync("10");
        await ExpectTextAsync(page, ".saveit-balance-grid", "9 mm (scrap)");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Feasible");
        Assert.Equal(1, await page.Locator(".saveit-svg-segment[data-segment-type='Scrap']").CountAsync());

        // Switching units updates displayed sample dimensions without changing physical lengths.
        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await ExpectTextAsync(page, "[data-sample-demand-box='true']", ": 5 cm");
        await ExpectTextAsync(page, "[data-sample-demand-box='true']", ": 3.5 cm");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-evaluation-status", "Feasible");

        // Zero kerf still emits a separating cut cue and not-to-scale callout.
        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await page.Locator("#settings-blade-width").FillAsync("0");
        await ExpectTextAsync(page, "[data-not-to-scale='true']", "0 mm kerf");

        tracker.AssertClean();
    }

    [Fact]
    public async Task Invalid_and_incompatible_settings_label_previous_diagram_stale_and_pass_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await FillValidMmSettingsAsync(page, stock: "100", blade: "3", kerfMode: "ActualCut", minRemnant: "10");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-status", "Ready");

        // Incompatible policy: conservative + partial kerf.
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ConservativePerPiece");
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("AllowPartialKerfAtStockEnd");

        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-status", "InvalidDraft");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-stale", "true");
        Assert.Equal(1, await page.Locator("[data-stale-banner='true']").CountAsync());
        Assert.Contains("Stale diagram", await page.Locator("[data-stale-banner='true']").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        await AssertNoAxeViolationsAsync(page, "Settings preview (stale invalid)");
        tracker.AssertClean();
    }

    /// <remarks>
    /// Out-of-order async preview response suppression is verified deterministically in
    /// <c>SettingsPreviewCoordinatorTests</c> (unit tests with controlled completion sources).
    /// </remarks>
    [Fact]
    public async Task Keyboard_focus_updates_contextual_feedback_for_geometric_and_non_geometric_settings()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);
        await FillValidMmSettingsAsync(page, stock: "120", blade: "3", kerfMode: "ActualCut", minRemnant: "10");
        await page.Locator("#settings-start-trim").FillAsync("5");
        await page.Locator("#settings-end-trim").FillAsync("5");
        await page.Locator("#preview-sample-select").SelectOptionAsync("remainder-threshold");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-sample", "remainder-threshold");

        // Remaining 7 setting focus-highlight checks (completing all 10 settings with startTrim, objective, requestedLimits).
        await page.Locator("#settings-unit").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "unit");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "NonGeometric");
        Assert.Contains("1,600", await page.Locator(".saveit-context-card").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        await page.Locator("#settings-stock-length").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "stockLength");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "Geometric");
        await Assertions.Expect(page.Locator(".saveit-svg-segment[data-segment-type='Piece'][data-highlighted='true']")).ToHaveCountAsync(2);

        await page.Locator("#settings-blade-width").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "bladeWidth");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "Geometric");
        await Assertions.Expect(page.Locator(".saveit-svg-segment[data-segment-type='Kerf'][data-highlighted='true']")).ToHaveCountAsync(2);

        await page.Locator("#settings-kerf-accounting-mode").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "kerfAccountingMode");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "Geometric");
        await ExpectAttrAsync(page, "[data-example-kind='boundary-policy']", "data-highlighted", "true");

        await page.Locator("#settings-actual-cut-boundary-policy").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "actualCutBoundaryPolicy");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "Geometric");
        await ExpectAttrAsync(page, "[data-example-kind='boundary-policy']", "data-highlighted", "true");

        await page.Locator("#settings-start-trim").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "startTrim");
        await Assertions.Expect(page.Locator(".saveit-svg-segment[data-segment-type='StartTrim'][data-highlighted='true']")).ToHaveCountAsync(1);
        Assert.Contains("trimming kerf", await page.Locator(".saveit-context-card").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        await page.Locator("#settings-end-trim").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "endTrim");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "Geometric");
        await Assertions.Expect(page.Locator(".saveit-svg-segment[data-segment-type='EndTrim'][data-highlighted='true']")).ToHaveCountAsync(1);

        await page.Locator("#settings-min-reusable-remnant").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "minReusableRemnant");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "Classification");
        await Assertions.Expect(page.Locator(".saveit-svg-segment[data-segment-type='ReusableRemnant'][data-highlighted='true']")).ToHaveCountAsync(1);

        await page.Locator("#settings-objective").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "objective");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "NonGeometric");
        await ExpectAttrAsync(page, "[data-example-kind='objective-comparison']", "data-highlighted", "true");

        await page.Locator("#settings-requested-evaluations").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-highlighted-setting", "requestedLimits");
        await ExpectAttrAsync(page, ".saveit-context-card", "data-effect-kind", "NonGeometric");
        Assert.Contains("server ceiling", await page.Locator(".saveit-context-card").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        tracker.AssertClean();
    }

    [Theory]
    [InlineData(320, 640, "320px")]
    [InlineData(375, 812, "375px")]
    public async Task Preview_panel_reflows_without_horizontal_overflow_and_passes_a11y(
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
        await FillValidMmSettingsAsync(page, stock: "100", blade: "3", kerfMode: "ActualCut", minRemnant: "10");
        await ExpectAttrAsync(page, ".saveit-preview-panel", "data-preview-status", "Ready");

        var metrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);

        Assert.True(
            metrics["scrollWidth"] <= metrics["clientWidth"] + 1,
            $"Settings preview page overflows horizontally at {label} ({metrics["scrollWidth"]:F1} > {metrics["clientWidth"]:F1}).");

        await AssertNoAxeViolationsAsync(page, $"Settings preview ({label})");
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

    private static async Task FillValidMmSettingsAsync(
        IPage page,
        string stock,
        string blade,
        string kerfMode,
        string minRemnant)
    {
        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await page.Locator("#settings-stock-length").FillAsync(stock);
        await page.Locator("#settings-blade-width").FillAsync(blade);
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync(kerfMode);
        await page.Locator("#settings-min-reusable-remnant").FillAsync(minRemnant);
    }

    private static async Task ExpectAttrAsync(IPage page, string selector, string attribute, string expected)
    {
        await page.WaitForFunctionAsync(
            "([sel, attr, exp]) => (document.querySelector(sel)?.getAttribute(attr) ?? '') === exp",
            new[] { selector, attribute, expected },
            new PageWaitForFunctionOptions { Timeout = 5000 });
    }

    /// <summary>Retries until the text changes, for edits that leave the status attributes unchanged.</summary>
    private static async Task ExpectTextAsync(IPage page, string selector, string expected)
    {
        await Assertions.Expect(page.Locator(selector)).ToContainTextAsync(expected);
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
