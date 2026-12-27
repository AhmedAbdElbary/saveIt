using System.Text;
using System.Text.RegularExpressions;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using UglyToad.PdfPig;

namespace CuttingOptimizer.IntegrationTests.Browser;

internal static class BrowserTestSupport
{
    public static readonly string[] Wcag21Tags = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

    public static RequestTracker AttachTracking(
        IPage page,
        string allowedOrigin,
        bool allowReportFailures = false,
        int? allowedDocumentStatus = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(allowedOrigin);

        var tracker = new RequestTracker(allowedOrigin, allowReportFailures, allowedDocumentStatus);
        page.Request += (_, request) =>
        {
            tracker.RecordRequest(request.Url);
        };
        page.Response += (_, response) =>
        {
            tracker.RecordResponse(response.Url, response.Status, response.Request.ResourceType);
        };
        page.RequestFailed += (_, request) =>
        {
            tracker.RecordRequestFailed(request.Url, request.ResourceType, request.Failure);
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

    public static async Task AssertNoAxeViolationsAsync(IPage page, string contextLabel)
    {
        ArgumentNullException.ThrowIfNull(page);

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

    public static async Task AssertNoHorizontalOverflowAsync(IPage page, string contextLabel)
    {
        ArgumentNullException.ThrowIfNull(page);

        var metrics = await page.EvaluateAsync<Dictionary<string, double>>("""
            () => ({
                scrollWidth: document.documentElement.scrollWidth,
                clientWidth: document.documentElement.clientWidth
            })
            """);

        Assert.True(
            metrics["scrollWidth"] <= metrics["clientWidth"] + 1,
            $"{contextLabel} overflows horizontally ({metrics["scrollWidth"]:F1} > {metrics["clientWidth"]:F1}).");
    }

    public static async Task AssertNoBrowserStorageAsync(IPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var counts = await page.EvaluateAsync<int[]>(
            "() => [window.localStorage.length, window.sessionStorage.length]");
        Assert.Equal(0, counts[0]);
        Assert.Equal(0, counts[1]);
    }

    public static async Task ExpectAttrAsync(
        IPage page,
        string selector,
        string attribute,
        string expected,
        float timeoutMs = 5_000)
    {
        ArgumentNullException.ThrowIfNull(page);

        await page.WaitForFunctionAsync(
            "([sel, attr, exp]) => (document.querySelector(sel)?.getAttribute(attr) ?? '') === exp",
            new[] { selector, attribute, expected },
            new PageWaitForFunctionOptions { Timeout = timeoutMs });
    }

    public static async Task ExpectValueAsync(
        IPage page,
        string selector,
        string expected,
        float timeoutMs = 5_000)
    {
        ArgumentNullException.ThrowIfNull(page);

        await page.WaitForFunctionAsync(
            "([sel, exp]) => (document.querySelector(sel)?.value ?? '') === exp",
            new[] { selector, expected },
            new PageWaitForFunctionOptions { Timeout = timeoutMs });
    }

    public static async Task ExpectTextAsync(IPage page, string selector, string expected)
    {
        ArgumentNullException.ThrowIfNull(page);

        await Assertions.Expect(page.Locator(selector)).ToContainTextAsync(expected);
    }

    public static async Task OpenInteractivePageAsync(
        IPage page,
        string url,
        string readySelector,
        float timeoutMs = 10_000)
    {
        ArgumentNullException.ThrowIfNull(page);

        var response = await page.GotoAsync(url, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle
        });

        Assert.NotNull(response);
        Assert.Equal(200, response.Status);

        await page.Locator(readySelector).WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Attached,
            Timeout = timeoutMs
        });
    }

    public static async Task FillValidMmSettingsAsync(
        IPage page,
        string stock,
        string blade,
        string kerfMode,
        string minRemnant,
        string boundaryPolicy = "RequireFullKerf",
        string startTrim = "0",
        string endTrim = "0",
        string objective = "BarsThenWaste")
    {
        ArgumentNullException.ThrowIfNull(page);

        await page.Locator("#settings-unit").SelectOptionAsync("mm");
        await page.Locator("#settings-stock-length").FillAsync(stock);
        await page.Locator("#settings-blade-width").FillAsync(blade);
        await page.Locator("#settings-kerf-accounting-mode").SelectOptionAsync(kerfMode);
        await page.Locator("#settings-actual-cut-boundary-policy").SelectOptionAsync(boundaryPolicy);
        await page.Locator("#settings-start-trim").FillAsync(startTrim);
        await page.Locator("#settings-end-trim").FillAsync(endTrim);
        await page.Locator("#settings-min-reusable-remnant").FillAsync(minRemnant);
        await page.Locator("#settings-objective").SelectOptionAsync(objective);
    }

    public static async Task<byte[]> ReadDownloadBytesAsync(IDownload download)
    {
        ArgumentNullException.ThrowIfNull(download);

        await using var stream = await download.CreateReadStreamAsync();
        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return memory.ToArray();
    }

    public static void AssertStartsWithPdfHeader(byte[] bytes)
    {
        Assert.True(bytes.Length >= 5, "PDF response must contain at least 5 bytes.");
        var prefix = Encoding.ASCII.GetString(bytes, 0, 5);
        Assert.Equal("%PDF-", prefix);
    }

    public static PdfInspectionResult InspectPdf(byte[] pdfBytes)
    {
        AssertStartsWithPdfHeader(pdfBytes);

        using var pdf = PdfDocument.Open(pdfBytes);
        var textBuilder = new StringBuilder();
        var fontNames = new List<string>();
        var fontSet = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 1; i <= pdf.NumberOfPages; i++)
        {
            var page = pdf.GetPage(i);
            textBuilder.AppendLine(page.Text);

            foreach (var letter in page.Letters)
            {
                if (!string.IsNullOrEmpty(letter.FontName) && fontSet.Add(letter.FontName))
                {
                    fontNames.Add(letter.FontName);
                }
            }
        }

        return new PdfInspectionResult(
            pdf.NumberOfPages,
            pdf.Information.Title ?? string.Empty,
            textBuilder.ToString(),
            fontNames);
    }

    internal sealed class PdfInspectionResult
    {
        public PdfInspectionResult(
            int pageCount,
            string title,
            string text,
            IReadOnlyList<string> fontNames)
        {
            PageCount = pageCount;
            Title = title;
            Text = text;
            FontNames = fontNames;
        }

        public int PageCount { get; }

        public string Title { get; }

        public string Text { get; }

        public IReadOnlyList<string> FontNames { get; }
    }

    internal sealed class RequestTracker
    {
        private readonly Uri _allowedOrigin;
        private readonly bool _allowReportFailures;
        private readonly int? _allowedDocumentStatus;

        public RequestTracker(
            string allowedOrigin,
            bool allowReportFailures = false,
            int? allowedDocumentStatus = null)
        {
            _allowedOrigin = new Uri(allowedOrigin);
            _allowReportFailures = allowReportFailures;
            _allowedDocumentStatus = allowedDocumentStatus;
        }

        public List<string> LoadedCssUrls { get; } = [];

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

        public void RecordResponse(string url, int status, string resourceType)
        {
            if (string.Equals(resourceType, "stylesheet", StringComparison.OrdinalIgnoreCase)
                || url.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                LoadedCssUrls.Add(url);
            }

            if (status >= 400)
            {
                if (_allowedDocumentStatus.HasValue
                    && status == _allowedDocumentStatus.Value
                    && string.Equals(resourceType, "document", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (_allowReportFailures && IsReportPdfUrl(url))
                {
                    return;
                }

                FailedAssets.Add($"{status} {url}");
            }
        }

        public void RecordRequestFailed(string url, string resourceType, string? failure)
        {
            if (!IsTrackedAssetResourceType(resourceType))
            {
                return;
            }

            if (_allowReportFailures && IsReportPdfUrl(url))
            {
                return;
            }

            var reason = string.IsNullOrWhiteSpace(failure) ? "failed" : failure;
            FailedAssets.Add($"{reason} ({resourceType}) {url}");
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

        private static bool IsTrackedAssetResourceType(string resourceType)
        {
            return string.Equals(resourceType, "stylesheet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourceType, "script", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourceType, "font", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourceType, "image", StringComparison.OrdinalIgnoreCase)
                || string.Equals(resourceType, "other", StringComparison.OrdinalIgnoreCase);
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

                var normalizedLocation = Regex.Replace(location, @":\d+:\d+$", string.Empty);
                return IsReportPdfUrl(normalizedLocation);
            }

            return false;
        }
    }
}
