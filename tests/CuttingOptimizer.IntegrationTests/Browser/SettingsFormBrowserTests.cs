using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Trait("Category", "Browser")]
public sealed class SettingsFormBrowserTests : IClassFixture<KestrelWebHostFixture>
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

    private readonly KestrelWebHostFixture _fixture;

    public SettingsFormBrowserTests(KestrelWebHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Settings_page_starts_with_approved_defaults_blank_required_fields_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);

        Assert.Equal(1, await page.Locator("h1").CountAsync());
        Assert.Equal("Cutting settings", (await page.Locator("h1").InnerTextAsync()).Trim());
        Assert.Equal("false", await page.Locator(".saveit-settings-root").GetAttributeAsync("data-draft-valid"));

        Assert.Equal(string.Empty, await page.Locator("#settings-unit").InputValueAsync());
        Assert.Equal(string.Empty, await page.Locator("#settings-stock-length").InputValueAsync());
        Assert.Equal(string.Empty, await page.Locator("#settings-blade-width").InputValueAsync());
        Assert.Equal(string.Empty, await page.Locator("#settings-kerf-accounting-mode").InputValueAsync());
        Assert.Equal(string.Empty, await page.Locator("#settings-min-reusable-remnant").InputValueAsync());

        Assert.Equal("0", await page.Locator("#settings-start-trim").InputValueAsync());
        Assert.Equal("0", await page.Locator("#settings-end-trim").InputValueAsync());
        Assert.Equal("RequireFullKerf", await page.Locator("#settings-actual-cut-boundary-policy").InputValueAsync());
        Assert.Equal("BarsThenWaste", await page.Locator("#settings-objective").InputValueAsync());

        Assert.Contains("in memory", await page.Locator(".cds--inline-notification--info").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("incomplete", await page.Locator(".cds--inline-notification--warning").InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        await AssertNoAxeViolationsAsync(page, "Settings page (initial)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Completing_form_validates_live_converts_units_losslessly_and_tracks_focus()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);

        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-input-revision", "1");

        await page.Locator("#settings-stock-length").FocusAsync();
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-active-setting", "stockLength");
        await page.Locator("#settings-stock-length").FillAsync("1200.5");

        await page.Locator("#settings-blade-width").FillAsync("0.000625");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ActualCut");
        await page.Locator("#settings-min-reusable-remnant").FillAsync("12.5");
        await page.Locator("#settings-start-trim").FillAsync("5");
        await page.Locator("#settings-end-trim").FillAsync("5.5");

        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");
        Assert.Contains("1190 mm", await page.Locator(".saveit-settings-summary-list").InnerTextAsync(), StringComparison.Ordinal);

        // Lossless switch mm -> cm -> m -> mm preserves exact decimal grid values.
        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await ExpectValueAsync(page, "#settings-stock-length", "120.05");
        await ExpectValueAsync(page, "#settings-blade-width", "0.0000625");
        await ExpectValueAsync(page, "#settings-min-reusable-remnant", "1.25");
        await ExpectValueAsync(page, "#settings-start-trim", "0.5");
        await ExpectValueAsync(page, "#settings-end-trim", "0.55");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");

        await page.Locator("#settings-unit").SelectOptionAsync("m");
        await ExpectValueAsync(page, "#settings-stock-length", "1.2005");
        await ExpectValueAsync(page, "#settings-blade-width", "0.000000625");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");

        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await ExpectValueAsync(page, "#settings-stock-length", "1200.5");
        await ExpectValueAsync(page, "#settings-blade-width", "0.000625");

        // Blank unit placeholder option is disabled once a unit has been selected.
        await ExpectOptionDisabledAsync(page, "#settings-unit option[value='']", disabled: true);

        // Pressing Enter does not reload or clear the transient draft.
        await page.Locator("#settings-stock-length").PressAsync("Enter");
        await ExpectValueAsync(page, "#settings-stock-length", "1200.5");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");

        await AssertNoAxeViolationsAsync(page, "Settings page (valid)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Incompatible_policy_and_invalid_inputs_show_aria_errors_without_silent_reset()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);

        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await page.Locator("#settings-stock-length").FillAsync("100");
        await page.Locator("#settings-blade-width").FillAsync("3");
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync("ConservativePerPiece");
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("AllowPartialKerfAtStockEnd");
        await page.Locator("#settings-min-reusable-remnant").FillAsync("10");

        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "false");
        Assert.Equal("ConservativePerPiece", await page.Locator("#settings-kerf-accounting-mode").InputValueAsync());
        Assert.Equal("AllowPartialKerfAtStockEnd", await page.Locator("#settings-actual-cut-boundary-policy").InputValueAsync());
        await ExpectAttrAsync(page, "#settings-actual-cut-boundary-policy", "aria-invalid", "true");
        var policyError = page.Locator("#settings-actual-cut-boundary-policy-error");
        Assert.Equal("alert", await policyError.GetAttributeAsync("role"));
        Assert.Contains("incompatible", await policyError.InnerTextAsync(), StringComparison.OrdinalIgnoreCase);

        // Off-grid length and invalid execution limit surface explicit inline errors.
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync("RequireFullKerf");
        await page.Locator("#settings-blade-width").FillAsync("0.001");
        await ExpectAttrAsync(page, "#settings-blade-width", "aria-invalid", "true");
        Assert.Equal("alert", await page.Locator("#settings-blade-width-error").GetAttributeAsync("role"));

        await page.Locator("#settings-blade-width").FillAsync("3");
        await page.Locator("#settings-requested-evaluations").FillAsync("500");
        await ExpectAttrAsync(page, "#settings-requested-execution-time", "aria-invalid", "true");

        await page.Locator("#settings-requested-execution-time").FillAsync("00:00:05");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "true");

        await page.Locator("#settings-requested-execution-time").FillAsync("00:00:11");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "false");
        await ExpectAttrAsync(page, "#settings-requested-execution-time", "aria-invalid", "true");

        // Invalid raw text is preserved when switching units and re-validated under the new unit.
        await page.Locator("#settings-blade-width").FillAsync("0.0001");
        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await ExpectValueAsync(page, "#settings-blade-width", "0.0001");
        await ExpectAttrAsync(page, "#settings-blade-width", "aria-invalid", "true");

        await AssertNoAxeViolationsAsync(page, "Settings page (invalid)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Reload_discards_transient_draft_and_reset_restores_defaults()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await OpenSettingsPageAsync(page);

        await ExpectOptionDisabledAsync(page, "#settings-unit option[value='']", disabled: false);
        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await ExpectOptionDisabledAsync(page, "#settings-unit option[value='']", disabled: true);
        await page.Locator("#settings-stock-length").FillAsync("2400");
        await page.Locator("#settings-start-trim").FillAsync("15");
        await ExpectValueAsync(page, "#settings-stock-length", "2400");

        await page.Locator("#settings-reset-button").ClickAsync();
        await ExpectValueAsync(page, "#settings-unit", string.Empty);
        await ExpectOptionDisabledAsync(page, "#settings-unit option[value='']", disabled: false);
        await ExpectValueAsync(page, "#settings-stock-length", string.Empty);
        await ExpectValueAsync(page, "#settings-start-trim", "0");
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-draft-valid", "false");

        await page.Locator("#settings-unit").SelectOptionAsync("cm");
        await page.Locator("#settings-stock-length").FillAsync("300");
        await ExpectValueAsync(page, "#settings-stock-length", "300");

        await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.Locator(".saveit-settings-root[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });
        Assert.Equal(string.Empty, await page.Locator("#settings-unit").InputValueAsync());
        Assert.Equal(string.Empty, await page.Locator("#settings-stock-length").InputValueAsync());
        Assert.Equal("0", await page.Locator("#settings-start-trim").InputValueAsync());
        tracker.AssertClean();
    }

    [Theory]
    [InlineData(320, 640, "320px")]
    [InlineData(375, 812, "375px")]
    public async Task Settings_page_reflows_without_horizontal_overflow_and_passes_a11y(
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

        var metrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);

        Assert.True(
            metrics["scrollWidth"] <= metrics["clientWidth"] + 1,
            $"Settings page overflows horizontally at {label} ({metrics["scrollWidth"]:F1} > {metrics["clientWidth"]:F1}).");

        await AssertNoAxeViolationsAsync(page, $"Settings page ({label})");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Header_settings_link_navigates_and_keyboard_focus_is_visible()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachTracking(page, _fixture.WebBaseUrl);

        await page.GotoAsync($"{_fixture.WebBaseUrl}/", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        await page.Locator("header a.cds--header__menu-item", new PageLocatorOptions { HasText = "Settings" }).ClickAsync();
        await page.Locator(".saveit-settings-root[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });

        await page.Locator("#settings-unit").FocusAsync();
        var hasVisibleFocus = await page.EvaluateAsync<bool>("""
            () => {
                const style = window.getComputedStyle(document.activeElement);
                return style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 1;
            }
            """);
        Assert.True(hasVisibleFocus, "Expected visible focus indicator on #settings-unit.");

        await page.Keyboard.PressAsync("Tab");
        Assert.Equal("settings-stock-length", await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));
        await ExpectAttrAsync(page, ".saveit-settings-root", "data-active-setting", "stockLength");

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

    private static async Task ExpectOptionDisabledAsync(IPage page, string selector, bool disabled)
    {
        await page.WaitForFunctionAsync(
            "([sel, exp]) => Boolean(document.querySelector(sel)?.disabled) === exp",
            new object[] { selector, disabled },
            new PageWaitForFunctionOptions { Timeout = 5000 });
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
