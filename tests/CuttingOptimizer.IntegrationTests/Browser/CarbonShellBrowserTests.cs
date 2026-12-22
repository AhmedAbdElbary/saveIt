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

        await AssertSkipLinkActivationAsync(page, requireFirstTabStop: false);
        await AssertNoAxeViolationsAsync(page, "Web host /");
        tracker.AssertClean();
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

        var response = await page.GotoAsync($"{_fixture.WebBaseUrl}/definitely-missing-page", new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(404, response.Status);
        Assert.Equal(1, await page.Locator("h1").CountAsync());
        Assert.Contains("Page not found", await page.Locator("h1").InnerTextAsync(), StringComparison.Ordinal);

        await AssertNoAxeViolationsAsync(page, "Web host /not-found");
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

        await AssertNoAxeViolationsAsync(page, "Controls harness (invalid, 375px)");
        tracker.AssertClean();
    }

    private static async Task AssertSkipLinkActivationAsync(IPage page, bool requireFirstTabStop)
    {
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
            // CuttingOptimizer.Web uses Blazor's template <FocusOnNavigate Selector="h1" /> in Routes.razor,
            // which sets the browser's initial sequential focus starting point to <h1>.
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
                if (allowedDocumentStatus == 404
                    && message.Text.Contains("404", StringComparison.Ordinal))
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
