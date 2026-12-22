using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using CuttingOptimizer.Ui.Components.Controls;
using CuttingOptimizer.Ui.Components.Shell;

namespace CuttingOptimizer.IntegrationTests.Browser;

public sealed class KestrelWebHostFixture : IAsyncLifetime
{
    private RealKestrelWebApplicationFactory? _webFactory;
    private WebApplication? _harnessApp;
    private IPlaywright? _playwright;

    public string WebBaseUrl { get; private set; } = string.Empty;

    public string HarnessBaseUrl { get; private set; } = string.Empty;

    public IBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _webFactory = new RealKestrelWebApplicationFactory();
        WebBaseUrl = _webFactory.StartAndGetBaseUrl();

        _harnessApp = await StartControlHarnessHostAsync();
        HarnessBaseUrl = ResolveServerAddress(_harnessApp);

        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args = ["--no-sandbox", "--disable-dev-shm-usage"]
        });
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();

        if (_harnessApp is not null)
        {
            await _harnessApp.StopAsync();
            await _harnessApp.DisposeAsync();
        }

        if (_webFactory is not null)
        {
            await _webFactory.DisposeAsync();
        }
    }

    private static async Task<WebApplication> StartControlHarnessHostAsync()
    {
        var repositoryRoot = FindRepositoryRoot();
        var uiWwwroot = Path.Combine(repositoryRoot, "src", "CuttingOptimizer.Ui", "wwwroot");

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
        });

        var app = builder.Build();
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(uiWwwroot),
            RequestPath = "/_content/CuttingOptimizer.Ui"
        });

        app.MapGet("/harness/controls", async context =>
        {
            var invalid = string.Equals(context.Request.Query["state"], "invalid", StringComparison.OrdinalIgnoreCase);
            var html = await RenderControlsHarnessHtmlAsync(context.RequestServices, invalid);
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(html);
        });

        await app.StartAsync();
        return app;
    }

    private static async Task<string> RenderControlsHarnessHtmlAsync(IServiceProvider services, bool invalid)
    {
        var loggerFactory = services.GetRequiredService<ILoggerFactory>();
        await using var htmlRenderer = new HtmlRenderer(services, loggerFactory);

        var body = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ControlsHarnessDocument.Invalid)] = invalid
            });
            var rendered = await htmlRenderer.RenderComponentAsync<ControlsHarnessDocument>(parameters);
            return rendered.ToHtmlString();
        });

        return $"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8" />
                <meta name="viewport" content="width=device-width, initial-scale=1.0" />
                <title>Controls harness — SaveIt test fixture</title>
                <link rel="stylesheet" href="/_content/CuttingOptimizer.Ui/css/carbon.css" />
            </head>
            <body>
                {body}
            </body>
            </html>
            """;
    }

    private static string ResolveServerAddress(WebApplication app)
    {
        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var address = addresses?.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new InvalidOperationException("Failed to resolve bound loopback Kestrel address for control harness.");
        }

        return address.TrimEnd('/');
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CuttingOptimizer.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate CuttingOptimizer.sln from the test output path.");
    }

    private sealed class RealKestrelWebApplicationFactory : WebApplicationFactory<Program>
    {
        private IHost? _kestrelHost;

        public string StartAndGetBaseUrl()
        {
            _ = Server;

            if (_kestrelHost is null)
            {
                throw new InvalidOperationException("Kestrel host failed to initialize.");
            }

            var server = _kestrelHost.Services.GetRequiredService<IServer>();
            var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
            var address = addresses?.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new InvalidOperationException("Failed to resolve bound loopback Kestrel address for Web host.");
            }

            return address.TrimEnd('/');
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

    private sealed class ControlsHarnessDocument : ComponentBase
    {
        [Parameter]
        public bool Invalid { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<AppShell>(0);
            builder.AddAttribute(1, nameof(AppShell.BrandPrefix), "SaveIt");
            builder.AddAttribute(2, nameof(AppShell.BrandName), "Control Harness");
            builder.AddAttribute(3, nameof(AppShell.HomeHref), "/harness/controls");
            builder.AddAttribute(4, nameof(AppShell.ChildContent), (RenderFragment)(contentBuilder =>
            {
                contentBuilder.OpenElement(10, "div");
                contentBuilder.AddAttribute(11, "class", "cds--row");
                contentBuilder.OpenElement(12, "div");
                contentBuilder.AddAttribute(13, "class", "cds--col-lg-8 cds--col-md-8 cds--col-sm-4 saveit-stack");

                contentBuilder.OpenElement(14, "h1");
                contentBuilder.AddAttribute(15, "class", "saveit-page-heading");
                contentBuilder.AddContent(16, "Native Carbon controls harness");
                contentBuilder.CloseElement();

                contentBuilder.OpenComponent<CarbonInlineNotification>(20);
                contentBuilder.AddAttribute(
                    21,
                    nameof(CarbonInlineNotification.Kind),
                    Invalid
                        ? CarbonInlineNotification.CarbonNotificationKind.Error
                        : CarbonInlineNotification.CarbonNotificationKind.Info);
                contentBuilder.AddAttribute(
                    22,
                    nameof(CarbonInlineNotification.Title),
                    Invalid ? "Validation error" : "Controls ready");
                contentBuilder.AddAttribute(
                    23,
                    nameof(CarbonInlineNotification.Subtitle),
                    Invalid
                        ? "Fix the highlighted fields before continuing."
                        : "Enter values to inspect label, helper, and focus wiring.");
                contentBuilder.AddAttribute(24, nameof(CarbonInlineNotification.Dismissible), true);
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonTextInput>(30);
                contentBuilder.AddAttribute(31, nameof(CarbonTextInput.Id), "sample-text-input");
                contentBuilder.AddAttribute(32, nameof(CarbonTextInput.Label), "Sample length label");
                contentBuilder.AddAttribute(33, nameof(CarbonTextInput.Value), Invalid ? "abc" : "2400");
                contentBuilder.AddAttribute(34, nameof(CarbonTextInput.HelperText), "Enter an exact decimal value.");
                contentBuilder.AddAttribute(
                    35,
                    nameof(CarbonTextInput.ErrorText),
                    Invalid ? "Length must contain digits only." : null);
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonSelect>(40);
                contentBuilder.AddAttribute(41, nameof(CarbonSelect.Id), "sample-select");
                contentBuilder.AddAttribute(42, nameof(CarbonSelect.Label), "Sample unit label");
                contentBuilder.AddAttribute(43, nameof(CarbonSelect.Value), Invalid ? string.Empty : "mm");
                contentBuilder.AddAttribute(44, nameof(CarbonSelect.HelperText), "Select a metric display unit.");
                contentBuilder.AddAttribute(
                    45,
                    nameof(CarbonSelect.ErrorText),
                    Invalid ? "A display unit is required." : null);
                contentBuilder.AddAttribute(46, nameof(CarbonSelect.ChildContent), (RenderFragment)(optionBuilder =>
                {
                    optionBuilder.OpenElement(47, "option");
                    optionBuilder.AddAttribute(48, "value", string.Empty);
                    optionBuilder.AddContent(49, "Select a unit");
                    optionBuilder.CloseElement();

                    optionBuilder.OpenElement(50, "option");
                    optionBuilder.AddAttribute(51, "value", "mm");
                    optionBuilder.AddContent(52, "Millimeters (mm)");
                    optionBuilder.CloseElement();

                    optionBuilder.OpenElement(53, "option");
                    optionBuilder.AddAttribute(54, "value", "cm");
                    optionBuilder.AddContent(55, "Centimeters (cm)");
                    optionBuilder.CloseElement();
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(60);
                contentBuilder.AddAttribute(61, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Primary);
                contentBuilder.AddAttribute(62, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(63, "Primary action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(70);
                contentBuilder.AddAttribute(71, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Secondary);
                contentBuilder.AddAttribute(72, nameof(CarbonButton.Disabled), true);
                contentBuilder.AddAttribute(73, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(74, "Disabled action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.CloseElement();
                contentBuilder.CloseElement();
            }));
            builder.CloseComponent();
        }
    }
}
