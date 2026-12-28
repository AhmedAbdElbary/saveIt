using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

[Trait("Category", "Browser")]
public sealed class CarbonShellBrowserTests : IClassFixture<KestrelWebHostFixture>
{
    private static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

    private readonly KestrelWebHostFixture _fixture;

    public CarbonShellBrowserTests(KestrelWebHostFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Web_home_loads_local_carbon_assets_with_zero_external_requests_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.WebBaseUrl);

        var response = await page.GotoAsync($"{_fixture.WebBaseUrl}/", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        Assert.Contains(tracker.LoadedCssUrls, static url => url.Contains("carbon", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, await page.Locator("h1").CountAsync());
        Assert.Equal("en", await page.Locator("html").GetAttributeAsync("lang"));

        var loadedFonts = await page.EvaluateAsync<string[]>("""
            async () => {
                await document.fonts.ready;
                return [...document.fonts].filter(f => f.status === 'loaded').map(f => f.family);
            }
            """);
        Assert.Contains(loadedFonts, static family => family.Contains("IBM Plex Sans", StringComparison.OrdinalIgnoreCase));

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        await AssertNoAxeViolationsAsync(page, "Web host /");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Web_enhanced_navigation_focuses_page_heading_across_routes()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.WebBaseUrl);

        var response = await page.GotoAsync($"{_fixture.WebBaseUrl}/", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        // Initial load keeps focus on document.body so Tab reaches the skip link first.
        await page.Keyboard.PressAsync("Tab");
        Assert.Contains(
            "cds--skip-to-content",
            await page.EvaluateAsync<string>("() => document.activeElement?.className ?? ''"),
            StringComparison.Ordinal);

        await page.EvaluateAsync("""
            () => {
                window.__focusedHeadings = [];
                document.addEventListener('focusin', (e) => {
                    if (e.target?.tagName === 'H1') {
                        window.__focusedHeadings.push((e.target.textContent ?? '').trim());
                    }
                });
            }
            """);

        foreach (var (href, expectedHeading) in new[]
        {
            ("/settings", "Cutting settings"),
            ("/jobs/new", "Submit optimization job"),
            ("/jobs", "Jobs")
        })
        {
            await page.Locator($"nav.cds--header__nav a[href='{href}']").ClickAsync();
            await page.WaitForURLAsync($"**{href}", new PageWaitForURLOptions { Timeout = 5000 });
            await page.WaitForFunctionAsync(
                "expected => document.querySelector('blazor-focus-on-navigate')?.getAttribute('selector') === 'h1' && (window.__focusedHeadings ?? []).some(h => h.includes(expected))",
                expectedHeading,
                new PageWaitForFunctionOptions { Timeout = 5000 });
        }

        // Wait for interactive circuit startup to settle so any console/asset errors are captured before leaving.
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        tracker.AssertClean();

        // Verify enhanced navigation back to / from /not-found focuses the home <h1> and keeps focus there (static SSR).
        await using var notFoundContext = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var notFoundPage = await notFoundContext.NewPageAsync();
        var notFoundTracker = AttachRequestAndErrorTracking(notFoundPage, _fixture.WebBaseUrl, allowedDocumentStatus: 404);
        var notFoundResponse = await notFoundPage.GotoAsync($"{_fixture.WebBaseUrl}/definitely-missing-page", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });
        Assert.NotNull(notFoundResponse);
        Assert.Equal(404, notFoundResponse.Status);

        await notFoundPage.Locator("a[href='/']").First.ClickAsync();
        await notFoundPage.WaitForFunctionAsync(
            "() => document.querySelector('blazor-focus-on-navigate')?.getAttribute('selector') === 'h1' && document.activeElement?.tagName === 'H1' && (document.activeElement.textContent ?? '').includes('SaveIt 1D Cutting Optimizer')",
            null,
            new PageWaitForFunctionOptions { Timeout = 5000 });

        notFoundTracker.AssertClean();
    }

    [Fact]
    public async Task Web_home_reflows_without_horizontal_overflow_at_320px()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 320, Height = 640 }
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"{_fixture.WebBaseUrl}/", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        var layout = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => {
                const notification = document.querySelector('.cds--inline-notification');
                return {
                    scrollWidth: document.documentElement.scrollWidth,
                    clientWidth: document.documentElement.clientWidth,
                    notificationRight: notification.getBoundingClientRect().right,
                    containerRight: notification.parentElement.getBoundingClientRect().right
                };
            }
            """);

        Assert.True(
            layout["scrollWidth"] <= layout["clientWidth"],
            $"Home page overflows horizontally ({layout["scrollWidth"]:F1} > {layout["clientWidth"]:F1}).");
        Assert.True(
            layout["notificationRight"] <= layout["containerRight"] + 0.5,
            $"Notification extends past its container ({layout["notificationRight"]:F1} > {layout["containerRight"]:F1}).");
    }

    [Fact]
    public async Task Web_not_found_page_preserves_shell_semantic_heading_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.WebBaseUrl, allowedDocumentStatus: 404);

        var response = await page.GotoAsync($"{_fixture.WebBaseUrl}/definitely-missing-page?from=skip-test", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(404, response.Status);
        Assert.Equal(1, await page.Locator("h1").CountAsync());
        Assert.Contains("Page not found", await page.Locator("h1").InnerTextAsync(), StringComparison.Ordinal);

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        await AssertNoAxeViolationsAsync(page, "Web host /not-found");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Web_not_found_double_slash_path_keeps_skip_link_same_origin_and_on_page()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.WebBaseUrl, allowedDocumentStatus: 404);

        var response = await page.GotoAsync($"{_fixture.WebBaseUrl}//evil.example/x", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(404, response.Status);

        var resolvedHref = await page.EvaluateAsync<string>(
            "() => new URL(document.querySelector('.cds--skip-to-content').getAttribute('href'), window.location.href).href");
        var pageOrigin = new Uri(page.Url).GetLeftPart(UriPartial.Authority);
        var resolvedUri = new Uri(resolvedHref);

        Assert.Equal(pageOrigin, resolvedUri.GetLeftPart(UriPartial.Authority));
        Assert.Equal("#main-content", resolvedUri.Fragment);

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        tracker.AssertClean();
    }

    [Theory]
    [InlineData("/boom", "/boom#main-content", "plain path")]
    [InlineData("/boom?tab=kerf&note=a%20b", "/boom?tab=kerf&note=a%20b#main-content", "query string")]
    [InlineData("/subpath/boom?from=err", "/subpath/boom?from=err#main-content", "path base")]
    [InlineData("/boom path/café?msg=hello%20world", "/boom%20path/caf%C3%A9?msg=hello%20world#main-content", "path needing encoding")]
    public async Task Web_exception_handler_preserves_original_url_in_skip_link(
        string requestPath,
        string expectedHref,
        string caseLabel)
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.ExceptionWebBaseUrl, allowedDocumentStatus: 500);

        var response = await page.GotoAsync($"{_fixture.ExceptionWebBaseUrl}{requestPath}", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(500, response.Status);
        Assert.Contains("Error", await page.Locator("h1").InnerTextAsync(), StringComparison.Ordinal);

        var actualHref = await page.Locator(".cds--skip-to-content").GetAttributeAsync("href");
        Assert.True(
            string.Equals(expectedHref, actualHref, StringComparison.Ordinal),
            $"Expected skip-link href '{expectedHref}' for {caseLabel}, got '{actualHref}'.");

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Web_exception_handler_double_slash_path_keeps_skip_link_same_origin_and_on_page()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.ExceptionWebBaseUrl, allowedDocumentStatus: 500);

        var response = await page.GotoAsync($"{_fixture.ExceptionWebBaseUrl}//evil.example/boom?x=1", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(500, response.Status);
        Assert.Contains("Error", await page.Locator("h1").InnerTextAsync(), StringComparison.Ordinal);

        var resolvedHref = await page.EvaluateAsync<string>(
            "() => new URL(document.querySelector('.cds--skip-to-content').getAttribute('href'), window.location.href).href");
        var pageOrigin = new Uri(page.Url).GetLeftPart(UriPartial.Authority);
        var resolvedUri = new Uri(resolvedHref);

        Assert.Equal(pageOrigin, resolvedUri.GetLeftPart(UriPartial.Authority));
        Assert.Equal("#main-content", resolvedUri.Fragment);

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Controls_harness_subpath_skip_link_preserves_base_path_and_query_string()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.HarnessBaseUrl);

        var response = await page.GotoAsync($"{_fixture.HarnessBaseUrl}/subpath/page?tab=kerf", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);
        Assert.Equal("/subpath/", await page.Locator("base").GetAttributeAsync("href"));
        Assert.Equal("/subpath/page?tab=kerf#main-content", await page.Locator(".cds--skip-to-content").GetAttributeAsync("href"));

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        tracker.AssertClean();
    }

    [Fact]
    public async Task Controls_harness_valid_state_wires_labels_helpers_keyboard_focus_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.HarnessBaseUrl);

        var response = await page.GotoAsync($"{_fixture.HarnessBaseUrl}/harness/controls", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        Assert.Equal("Sample length label", await page.Locator("label[for='sample-text-input']").InnerTextAsync());
        Assert.Equal("sample-text-input-helper", await page.Locator("#sample-text-input").GetAttributeAsync("aria-describedby"));
        Assert.Null(await page.Locator("#sample-text-input").GetAttributeAsync("aria-invalid"));

        Assert.Equal("Sample unit label", await page.Locator("label[for='sample-select']").InnerTextAsync());
        Assert.Equal("sample-select-helper", await page.Locator("#sample-select").GetAttributeAsync("aria-describedby"));
        Assert.Null(await page.Locator("#sample-select").GetAttributeAsync("aria-invalid"));

        var infoNotification = page.Locator(".cds--inline-notification--info");
        Assert.Equal("status", await infoNotification.GetAttributeAsync("role"));
        Assert.True(await infoNotification.Locator("svg").CountAsync() >= 1);

        await AssertCarbonControlDimensionsAsync(page);
        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        await AssertKeyboardTabOrderAsync(page);
        await AssertNoAxeViolationsAsync(page, "Controls harness (valid)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Controls_harness_invalid_state_wires_aria_errors_non_color_cues_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 375, Height = 812 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.HarnessBaseUrl);

        var response = await page.GotoAsync($"{_fixture.HarnessBaseUrl}/harness/controls?state=invalid", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        var textInput = page.Locator("#sample-text-input");
        Assert.Equal("true", await textInput.GetAttributeAsync("aria-invalid"));
        var textDescribedBy = await textInput.GetAttributeAsync("aria-describedby");
        Assert.NotNull(textDescribedBy);
        Assert.Contains("sample-text-input-error", textDescribedBy, StringComparison.Ordinal);
        Assert.Contains("sample-text-input-helper", textDescribedBy, StringComparison.Ordinal);

        var textError = page.Locator("#sample-text-input-error");
        Assert.Equal("alert", await textError.GetAttributeAsync("role"));
        Assert.Contains("Length must contain digits only.", await textError.InnerTextAsync(), StringComparison.Ordinal);
        Assert.True(await page.Locator(".cds--text-input__invalid-icon").CountAsync() >= 1);

        var selectInput = page.Locator("#sample-select");
        Assert.Equal("true", await selectInput.GetAttributeAsync("aria-invalid"));
        var selectDescribedBy = await selectInput.GetAttributeAsync("aria-describedby");
        Assert.NotNull(selectDescribedBy);
        Assert.Contains("sample-select-error", selectDescribedBy, StringComparison.Ordinal);
        Assert.Contains("sample-select-helper", selectDescribedBy, StringComparison.Ordinal);

        var selectError = page.Locator("#sample-select-error");
        Assert.Equal("alert", await selectError.GetAttributeAsync("role"));
        Assert.True(await page.Locator(".cds--select__invalid-icon").CountAsync() >= 1);

        var errorNotification = page.Locator(".cds--inline-notification--error");
        Assert.Equal("alert", await errorNotification.GetAttributeAsync("role"));
        Assert.True(await errorNotification.Locator("svg").CountAsync() >= 1);
        Assert.Contains("Error:", await errorNotification.InnerTextAsync(), StringComparison.Ordinal);

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: true);
        await AssertNoAxeViolationsAsync(page, "Controls harness (invalid, 375px)");
        tracker.AssertClean();
    }

    [Fact]
    public async Task Controls_harness_interactive_wires_values_focus_blur_and_callbacks_via_blazor_runtime()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.HarnessBaseUrl);

        var response = await page.GotoAsync($"{_fixture.HarnessBaseUrl}/harness/interactive", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await page.Locator("#harness-state[data-interactive='true']").WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = 5000
        });

        var inputModeField = page.Locator("#input-mode-input");
        await inputModeField.FocusAsync();
        await ExpectStateAsync(page, "state-input-mode-focus-count", "1");

        await inputModeField.FillAsync("12.34abc");
        await ExpectStateAsync(page, "state-input-mode-value", "12.34abc");
        await inputModeField.BlurAsync();
        await ExpectStateAsync(page, "state-input-mode-blur-count", "1");

        var changeModeField = page.Locator("#change-mode-input");
        await changeModeField.FocusAsync();
        await ExpectStateAsync(page, "state-change-mode-focus-count", "1");

        await changeModeField.PressSequentiallyAsync("99.9xyz");
        await page.WaitForTimeoutAsync(150);
        Assert.Equal("1200", await page.Locator("#state-change-mode-value").InnerTextAsync());

        await changeModeField.BlurAsync();
        await ExpectStateAsync(page, "state-change-mode-value", "120099.9xyz");
        await ExpectStateAsync(page, "state-change-mode-blur-count", "1");

        var selectField = page.Locator("#interactive-unit-select");
        await selectField.FocusAsync();
        await ExpectStateAsync(page, "state-select-focus-count", "1");

        await selectField.SelectOptionAsync("cm");
        await ExpectStateAsync(page, "state-select-value", "cm");
        await selectField.SelectOptionAsync(string.Empty);
        await ExpectStateAsync(page, "state-select-value", string.Empty);

        await selectField.BlurAsync();
        await ExpectStateAsync(page, "state-select-blur-count", "1");

        var primaryButton = page.Locator("#interactive-primary-btn");
        await primaryButton.ClickAsync();
        await ExpectStateAsync(page, "state-button-click-count", "1");
        await primaryButton.ClickAsync();
        await ExpectStateAsync(page, "state-button-click-count", "2");

        Assert.True(await page.Locator("#interactive-disabled-btn").IsDisabledAsync());
        Assert.Equal("0", await page.Locator("#state-disabled-button-click-count").InnerTextAsync());

        await page.Locator(".cds--inline-notification__close-button").ClickAsync();
        await ExpectStateAsync(page, "state-notification-dismiss-count", "1");
        await ExpectStateAsync(page, "state-notification-visible", "false");
        Assert.Equal(0, await page.Locator(".cds--inline-notification").CountAsync());

        await AssertNoAxeViolationsAsync(page, "Controls harness (interactive)");
        tracker.AssertClean();
    }

    [Theory]
    [InlineData(375, 812, "375px narrow")]
    [InlineData(320, 640, "320px 400% zoom")]
    public async Task App_shell_navigation_remains_reachable_by_keyboard_and_touch_below_66rem(
        int width,
        int height,
        string label)
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = width, Height = height }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.HarnessBaseUrl);

        var response = await page.GotoAsync($"{_fixture.HarnessBaseUrl}/harness/navigation", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        var navLinks = page.Locator("nav.cds--header__nav a.cds--header__menu-item");
        Assert.Equal(3, await navLinks.CountAsync());
        Assert.Equal(3, await page.Locator("header a[href^='/harness/navigation#']").CountAsync());

        foreach (var expectedText in new[] { "Jobs", "Settings", "Reports" })
        {
            var link = navLinks.Filter(new LocatorFilterOptions { HasText = expectedText });
            Assert.True(await link.IsVisibleAsync(), $"Expected navigation link '{expectedText}' to be visible at {label}.");

            var box = await link.BoundingBoxAsync();
            Assert.NotNull(box);
            Assert.True(box.Height >= 44, $"Expected '{expectedText}' target height >= 44px at {label}, got {box.Height:F1}px.");
        }

        var layout = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => {
                const header = document.querySelector('header.cds--header').getBoundingClientRect();
                const main = document.querySelector('main.saveit-main-content').getBoundingClientRect();
                return {
                    headerBottom: header.bottom,
                    mainTop: main.top,
                    scrollWidth: document.documentElement.scrollWidth,
                    clientWidth: document.documentElement.clientWidth
                };
            }
            """);
        Assert.True(
            layout["headerBottom"] <= layout["mainTop"] + 1,
            $"Header (bottom {layout["headerBottom"]:F1}) overlapped main (top {layout["mainTop"]:F1}) at {label}.");
        Assert.True(
            layout["scrollWidth"] <= layout["clientWidth"] + 1,
            $"Unexpected horizontal overflow ({layout["scrollWidth"]:F1} > {layout["clientWidth"]:F1}) at {label}.");

        await page.Keyboard.PressAsync("Tab");
        Assert.Contains("cds--skip-to-content", await page.EvaluateAsync<string>("() => document.activeElement?.className ?? ''"), StringComparison.Ordinal);

        await page.Keyboard.PressAsync("Tab");
        Assert.Contains("cds--header__name", await page.EvaluateAsync<string>("() => document.activeElement?.className ?? ''"), StringComparison.Ordinal);

        foreach (var expectedText in new[] { "Jobs", "Settings", "Reports" })
        {
            await page.Keyboard.PressAsync("Tab");
            var activeText = await page.EvaluateAsync<string>("() => (document.activeElement?.textContent ?? '').trim()");
            Assert.Equal(expectedText, activeText);
        }

        await AssertNoAxeViolationsAsync(page, $"AppShell navigation ({label})");
        tracker.AssertClean();
    }

    [Fact]
    public async Task App_shell_navigation_stays_inline_in_wide_header_without_duplicates_and_passes_a11y()
    {
        await using var context = await _fixture.Browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 }
        });
        var page = await context.NewPageAsync();
        var tracker = AttachRequestAndErrorTracking(page, _fixture.HarnessBaseUrl);

        var response = await page.GotoAsync($"{_fixture.HarnessBaseUrl}/harness/navigation", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        var navLinks = page.Locator("nav.cds--header__nav a.cds--header__menu-item");
        Assert.Equal(3, await navLinks.CountAsync());
        Assert.Equal(3, await page.Locator("header a[href^='/harness/navigation#']").CountAsync());

        foreach (var expectedText in new[] { "Jobs", "Settings", "Reports" })
        {
            var link = navLinks.Filter(new LocatorFilterOptions { HasText = expectedText });
            Assert.True(await link.IsVisibleAsync(), $"Expected navigation link '{expectedText}' to be visible at 1280px.");
        }

        var headerMetrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => {
                const header = document.querySelector('header.cds--header');
                const nav = document.querySelector('nav.cds--header__nav');
                const headerRect = header.getBoundingClientRect();
                const navRect = nav.getBoundingClientRect();
                return {
                    headerHeight: headerRect.height,
                    navTop: navRect.top,
                    headerTop: headerRect.top
                };
            }
            """);
        Assert.Equal(48, headerMetrics["headerHeight"], precision: 1);
        Assert.Equal(headerMetrics["headerTop"], headerMetrics["navTop"], precision: 1);

        await AssertNoAxeViolationsAsync(page, "AppShell navigation (1280px wide)");
        tracker.AssertClean();
    }

    private static async Task ExpectStateAsync(IPage page, string elementId, string expected)
    {
        await page.WaitForFunctionAsync(
            "([id, expected]) => (document.getElementById(id)?.textContent ?? '') === expected",
            new[] { elementId, expected },
            new PageWaitForFunctionOptions { Timeout = 5000 });
    }

    private static async Task AssertCarbonControlDimensionsAsync(IPage page)
    {
        var dimensions = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => {
                const textInput = document.getElementById('sample-text-input');
                const selectInput = document.getElementById('sample-select');
                const buttonSm = document.getElementById('sample-btn-sm');
                const buttonMd = document.getElementById('sample-btn-md');
                const buttonLg = document.getElementById('sample-btn-lg');
                const textStyle = window.getComputedStyle(textInput);
                const selectStyle = window.getComputedStyle(selectInput);
                const buttonSmStyle = window.getComputedStyle(buttonSm);
                const buttonMdStyle = window.getComputedStyle(buttonMd);
                const buttonLgStyle = window.getComputedStyle(buttonLg);
                return {
                    textHeight: parseFloat(textStyle.height),
                    textPaddingInlineStart: parseFloat(textStyle.paddingInlineStart),
                    selectHeight: parseFloat(selectStyle.height),
                    selectPaddingInlineStart: parseFloat(selectStyle.paddingInlineStart),
                    buttonSmallMinHeight: parseFloat(buttonSmStyle.minHeight),
                    buttonMediumMinHeight: parseFloat(buttonMdStyle.minHeight),
                    buttonLargeMinHeight: parseFloat(buttonLgStyle.minHeight),
                    buttonMediumPaddingInlineStart: parseFloat(buttonMdStyle.paddingInlineStart),
                    rootFontSize: parseFloat(window.getComputedStyle(document.documentElement).fontSize)
                };
            }
            """);

        // Carbon layout tokens at root font size (16px default):
        // - text-input and select default to size.height.md (2.5rem = 40px) and density.padding-inline.normal (1rem = 16px).
        // - buttons map Small/Medium/Large via cds--layout--size-sm/md/lg to 2rem/2.5rem/3rem (32px/40px/48px).
        var rootFontSize = dimensions["rootFontSize"];
        var expectedSmallHeight = 2.0 * rootFontSize;
        var expectedMediumHeight = 2.5 * rootFontSize;
        var expectedLargeHeight = 3.0 * rootFontSize;
        var expectedPaddingInline = 1.0 * rootFontSize;

        Assert.Equal(expectedMediumHeight, dimensions["textHeight"], precision: 1);
        Assert.Equal(expectedPaddingInline, dimensions["textPaddingInlineStart"], precision: 1);
        Assert.Equal(expectedMediumHeight, dimensions["selectHeight"], precision: 1);
        Assert.Equal(expectedPaddingInline, dimensions["selectPaddingInlineStart"], precision: 1);
        Assert.Equal(expectedSmallHeight, dimensions["buttonSmallMinHeight"], precision: 1);
        Assert.Equal(expectedMediumHeight, dimensions["buttonMediumMinHeight"], precision: 1);
        Assert.Equal(expectedLargeHeight, dimensions["buttonLargeMinHeight"], precision: 1);
        Assert.Equal(expectedPaddingInline - 1.0, dimensions["buttonMediumPaddingInlineStart"], precision: 1);
    }

    private static async Task AssertSkipLinkActivationAsync(IPage page, bool requireFirstTabStop)
    {
        var initialUrl = new Uri(page.Url);
        var expectedPathAndQuery = initialUrl.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped);

        var firstFocusableClass = await page.EvaluateAsync<string>("""
            () => {
                const first = document.querySelector('a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])');
                return first?.className ?? '';
            }
            """);
        Assert.Contains("cds--skip-to-content", firstFocusableClass, StringComparison.Ordinal);

        var skipLink = page.Locator(".cds--skip-to-content");
        if (requireFirstTabStop)
        {
            await page.Keyboard.PressAsync("Tab");
            var activeSkipClass = await page.EvaluateAsync<string>(
                "() => document.activeElement?.className ?? ''");
            Assert.Contains("cds--skip-to-content", activeSkipClass, StringComparison.Ordinal);
        }
        else
        {
            await skipLink.FocusAsync();
        }

        var skipLinkVisibleOnFocus = await page.EvaluateAsync<bool>("""
            () => {
                const rect = document.activeElement?.getBoundingClientRect();
                return rect !== undefined && rect.width > 0 && rect.height > 0;
            }
            """);
        Assert.True(skipLinkVisibleOnFocus, "Expected skip link to become visible when focused.");

        await page.Keyboard.PressAsync("Enter");
        var focusedId = await page.EvaluateAsync<string>(
            "() => document.activeElement?.id ?? ''");
        Assert.Equal("main-content", focusedId);

        var afterUrl = new Uri(page.Url);
        Assert.Equal(expectedPathAndQuery, afterUrl.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped));
        Assert.Equal("#main-content", afterUrl.Fragment);
    }

    private static async Task AssertKeyboardTabOrderAsync(IPage page)
    {
        await page.Locator("#sample-text-input").FocusAsync();
        Assert.Equal("sample-text-input", await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));

        var hasVisibleFocus = await page.EvaluateAsync<bool>("""
            () => {
                const style = window.getComputedStyle(document.activeElement);
                return style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 1;
            }
            """);
        Assert.True(hasVisibleFocus, "Expected visible focus outline on #sample-text-input.");

        await page.Keyboard.PressAsync("Tab");
        Assert.Equal("sample-select", await page.EvaluateAsync<string>("() => document.activeElement?.id ?? ''"));

        await page.Keyboard.PressAsync("Tab");
        Assert.Equal("Primary action", await page.EvaluateAsync<string>("() => (document.activeElement?.textContent ?? '').trim()"));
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

    private static RequestTracker AttachRequestAndErrorTracking(
        IPage page,
        string allowedOrigin,
        int? allowedDocumentStatus = null)
    {
        var tracker = new RequestTracker(allowedOrigin, allowedDocumentStatus);
        page.Request += (_, request) =>
        {
            tracker.RecordRequest(request.Url);
        };
        page.Response += (_, response) =>
        {
            tracker.RecordResponse(response.Url, response.Status, response.Request.ResourceType);
        };
        page.PageError += (_, error) =>
        {
            tracker.PageErrors.Add(error);
        };
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
            {
                if (allowedDocumentStatus.HasValue
                    && message.Text.Contains(allowedDocumentStatus.Value.ToString(), StringComparison.Ordinal))
                {
                    return;
                }

                tracker.ConsoleErrors.Add($"{message.Text} ({message.Location})");
            }
        };

        return tracker;
    }

    private sealed class RequestTracker
    {
        private readonly Uri _allowedOrigin;
        private readonly int? _allowedDocumentStatus;

        public RequestTracker(string allowedOrigin, int? allowedDocumentStatus)
        {
            _allowedOrigin = new Uri(allowedOrigin);
            _allowedDocumentStatus = allowedDocumentStatus;
        }

        public List<string> ExternalRequests { get; } = [];

        public List<string> FailedAssets { get; } = [];

        public List<string> LoadedCssUrls { get; } = [];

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

        public void RecordResponse(string url, int status, string resourceType)
        {
            if (resourceType == "stylesheet" && status == 200)
            {
                LoadedCssUrls.Add(url);
            }

            if (resourceType == "document" && _allowedDocumentStatus.HasValue && status == _allowedDocumentStatus.Value)
            {
                return;
            }

            if (status >= 400)
            {
                FailedAssets.Add($"{status} {url} ({resourceType})");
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
