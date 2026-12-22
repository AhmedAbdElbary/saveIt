using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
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
    private WebApplication? _exceptionWebApp;
    private WebApplication? _harnessApp;
    private IPlaywright? _playwright;

    public string WebBaseUrl { get; private set; } = string.Empty;

    public string ExceptionWebBaseUrl { get; private set; } = string.Empty;

    public string HarnessBaseUrl { get; private set; } = string.Empty;

    public IBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        _webFactory = new RealKestrelWebApplicationFactory();
        WebBaseUrl = _webFactory.StartAndGetBaseUrl();

        _exceptionWebApp = await StartExceptionWebHostAsync();
        ExceptionWebBaseUrl = ResolveServerAddress(_exceptionWebApp);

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

        if (_exceptionWebApp is not null)
        {
            await _exceptionWebApp.StopAsync();
            await _exceptionWebApp.DisposeAsync();
        }

        if (_webFactory is not null)
        {
            await _webFactory.DisposeAsync();
        }
    }

    private static async Task<WebApplication> StartExceptionWebHostAsync()
    {
        var repositoryRoot = FindRepositoryRoot();
        var webProjectDir = Path.Combine(repositoryRoot, "src", "CuttingOptimizer.Web");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = "CuttingOptimizer.Web",
            EnvironmentName = Environments.Production,
            ContentRootPath = webProjectDir,
            WebRootPath = Path.Combine(webProjectDir, "wwwroot")
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.WebHost.UseStaticWebAssets();
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/subpath", StringComparison.OrdinalIgnoreCase, out var remaining))
            {
                context.Request.PathBase = context.Request.PathBase.Add("/subpath");
                context.Request.Path = remaining;
            }

            await next();
        });
        app.UseExceptionHandler("/Error", createScopeForErrors: true);
        app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
        app.Use(async (context, next) =>
        {
            var rawPath = context.Request.Path.Value;
            if (string.Equals(rawPath, "/boom", StringComparison.Ordinal)
                || string.Equals(rawPath, "/boom path/café", StringComparison.Ordinal)
                || string.Equals(rawPath, "//evil.example/boom", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Simulated unhandled exception for skip-link test.");
            }

            await next();
        });
        app.UseAntiforgery();

        var manifestPath = Path.Combine(AppContext.BaseDirectory, "CuttingOptimizer.Web.staticwebassets.endpoints.json");
        app.MapStaticAssets(manifestPath);
        app.MapRazorComponents<CuttingOptimizer.Web.Components.App>()
            .AddInteractiveServerRenderMode();

        await app.StartAsync();
        return app;
    }

    private static async Task<WebApplication> StartControlHarnessHostAsync()
    {
        var repositoryRoot = FindRepositoryRoot();
        var webProjectDir = Path.Combine(repositoryRoot, "src", "CuttingOptimizer.Web");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = "CuttingOptimizer.Web",
            ContentRootPath = webProjectDir,
            WebRootPath = Path.Combine(webProjectDir, "wwwroot")
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.WebHost.UseStaticWebAssets();
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents();

        var app = builder.Build();
        app.UseAntiforgery();

        var manifestPath = Path.Combine(AppContext.BaseDirectory, "CuttingOptimizer.Web.staticwebassets.endpoints.json");
        app.MapStaticAssets(manifestPath);
        app.MapRazorComponents<HarnessApp>()
            .AddInteractiveServerRenderMode();

        await app.StartAsync();
        return app;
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

    public sealed class HarnessApp : ComponentBase
    {
        [CascadingParameter]
        private HttpContext? HttpContext { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            var isSubpath = HttpContext?.Request.Path.StartsWithSegments("/subpath", StringComparison.OrdinalIgnoreCase) == true;
            var baseHref = isSubpath ? "/subpath/" : "/";

            builder.AddMarkupContent(0, "<!DOCTYPE html>");
            builder.OpenElement(1, "html");
            builder.AddAttribute(2, "lang", "en");

            builder.OpenElement(3, "head");
            builder.AddMarkupContent(4, "<meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
            builder.OpenElement(5, "base");
            builder.AddAttribute(6, "href", baseHref);
            builder.CloseElement();
            builder.OpenElement(7, "title");
            builder.AddContent(8, "Controls harness — SaveIt test fixture");
            builder.CloseElement();
            builder.OpenElement(9, "link");
            builder.AddAttribute(10, "rel", "stylesheet");
            builder.AddAttribute(11, "href", "/_content/CuttingOptimizer.Ui/css/carbon.css");
            builder.CloseElement();
            builder.CloseElement();

            builder.OpenElement(12, "body");
            builder.OpenComponent<Router>(13);
            builder.AddAttribute(14, nameof(Router.AppAssembly), typeof(KestrelWebHostFixture).Assembly);
            builder.AddAttribute(15, nameof(Router.Found), (RenderFragment<Microsoft.AspNetCore.Components.RouteData>)(routeData => foundBuilder =>
            {
                foundBuilder.OpenComponent<RouteView>(16);
                foundBuilder.AddAttribute(17, nameof(RouteView.RouteData), routeData);
                foundBuilder.CloseComponent();
            }));
            builder.CloseComponent();

            builder.OpenElement(18, "script");
            builder.AddAttribute(19, "src", "/_framework/blazor.web.js");
            builder.CloseElement();
            builder.CloseElement();

            builder.CloseElement();
        }
    }

    [Route("/harness/controls")]
    public sealed class ControlsHarnessPage : ComponentBase
    {
        [SupplyParameterFromQuery(Name = "state")]
        public string? State { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            var invalid = string.Equals(State, "invalid", StringComparison.OrdinalIgnoreCase);
            builder.OpenComponent<ControlsHarnessDocument>(0);
            builder.AddAttribute(1, nameof(ControlsHarnessDocument.Invalid), invalid);
            builder.CloseComponent();
        }
    }

    [Route("/subpath/page")]
    public sealed class SubpathHarnessPage : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<ControlsHarnessDocument>(0);
            builder.AddAttribute(1, nameof(ControlsHarnessDocument.Invalid), false);
            builder.CloseComponent();
        }
    }

    [Route("/harness/navigation")]
    public sealed class NavigationHarnessPage : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<AppShell>(0);
            builder.AddAttribute(1, nameof(AppShell.BrandPrefix), "SaveIt");
            builder.AddAttribute(2, nameof(AppShell.BrandName), "1D Cutting Optimizer");
            builder.AddAttribute(3, nameof(AppShell.HomeHref), "/harness/navigation");
            builder.AddAttribute(4, nameof(AppShell.NavigationContent), (RenderFragment)(navBuilder =>
            {
                navBuilder.OpenElement(10, "ul");
                navBuilder.AddAttribute(11, "class", "cds--header__menu-bar");
                foreach (var (href, label) in new (string Href, string Label)[]
                {
                    ("/harness/navigation#jobs", "Jobs"),
                    ("/harness/navigation#settings", "Settings"),
                    ("/harness/navigation#reports", "Reports")
                })
                {
                    navBuilder.OpenElement(12, "li");
                    navBuilder.OpenElement(13, "a");
                    navBuilder.AddAttribute(14, "class", "cds--header__menu-item");
                    navBuilder.AddAttribute(15, "href", href);
                    navBuilder.AddContent(16, label);
                    navBuilder.CloseElement();
                    navBuilder.CloseElement();
                }

                navBuilder.CloseElement();
            }));
            builder.AddAttribute(5, nameof(AppShell.ChildContent), (RenderFragment)(contentBuilder =>
            {
                contentBuilder.OpenElement(20, "div");
                contentBuilder.AddAttribute(21, "class", "cds--row");
                contentBuilder.OpenElement(22, "div");
                contentBuilder.AddAttribute(23, "class", "cds--col-lg-8 cds--col-md-8 cds--col-sm-4 saveit-stack");

                contentBuilder.OpenElement(24, "h1");
                contentBuilder.AddAttribute(25, "class", "saveit-page-heading");
                contentBuilder.AddContent(26, "Navigation harness");
                contentBuilder.CloseElement();

                contentBuilder.OpenElement(27, "p");
                contentBuilder.AddAttribute(28, "class", "saveit-page-lead");
                contentBuilder.AddContent(29, "Exercises populated AppShell NavigationContent across narrow and wide viewports.");
                contentBuilder.CloseElement();

                contentBuilder.CloseElement();
                contentBuilder.CloseElement();
            }));
            builder.CloseComponent();
        }
    }

    [Route("/harness/interactive")]
    public sealed class InteractiveHarnessPage : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<ControlsHarnessInteractive>(0);
            builder.AddComponentRenderMode(new InteractiveServerRenderMode(prerender: true));
            builder.CloseComponent();
        }
    }

    public sealed class ControlsHarnessInteractive : ComponentBase
    {
        private string? _inputModeValue = "2400";
        private int _inputModeFocusCount;
        private int _inputModeBlurCount;

        private string? _changeModeValue = "1200";
        private int _changeModeFocusCount;
        private int _changeModeBlurCount;

        private string? _selectedUnit = "mm";
        private int _selectFocusCount;
        private int _selectBlurCount;

        private int _buttonClickCount;
        private int _disabledButtonClickCount;
        private bool _notificationVisible = true;
        private int _notificationDismissCount;
        private bool _isInteractive;

        protected override void OnAfterRender(bool firstRender)
        {
            if (firstRender && !_isInteractive)
            {
                _isInteractive = true;
                StateHasChanged();
            }
        }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<AppShell>(0);
            builder.AddAttribute(1, nameof(AppShell.BrandPrefix), "SaveIt");
            builder.AddAttribute(2, nameof(AppShell.BrandName), "Interactive Control Harness");
            builder.AddAttribute(3, nameof(AppShell.HomeHref), "/harness/interactive");
            builder.AddAttribute(4, nameof(AppShell.ChildContent), (RenderFragment)(contentBuilder =>
            {
                contentBuilder.OpenElement(10, "div");
                contentBuilder.AddAttribute(11, "class", "cds--row");
                contentBuilder.OpenElement(12, "div");
                contentBuilder.AddAttribute(13, "class", "cds--col-lg-8 cds--col-md-8 cds--col-sm-4 saveit-stack");

                contentBuilder.OpenElement(14, "h1");
                contentBuilder.AddAttribute(15, "class", "saveit-page-heading");
                contentBuilder.AddContent(16, "Interactive Carbon controls harness");
                contentBuilder.CloseElement();

                if (_notificationVisible)
                {
                    contentBuilder.OpenComponent<CarbonInlineNotification>(20);
                    contentBuilder.AddAttribute(21, nameof(CarbonInlineNotification.Kind), CarbonInlineNotification.CarbonNotificationKind.Info);
                    contentBuilder.AddAttribute(22, nameof(CarbonInlineNotification.Title), "Interactive controls ready");
                    contentBuilder.AddAttribute(23, nameof(CarbonInlineNotification.Subtitle), "Dismiss to verify OnDismiss callback wiring.");
                    contentBuilder.AddAttribute(24, nameof(CarbonInlineNotification.Dismissible), true);
                    contentBuilder.AddAttribute(25, nameof(CarbonInlineNotification.OnDismiss), EventCallback.Factory.Create(this, HandleNotificationDismiss));
                    contentBuilder.CloseComponent();
                }

                contentBuilder.OpenComponent<CarbonTextInput>(30);
                contentBuilder.AddAttribute(31, nameof(CarbonTextInput.Id), "input-mode-input");
                contentBuilder.AddAttribute(32, nameof(CarbonTextInput.Label), "UpdateOnInput true length");
                contentBuilder.AddAttribute(33, nameof(CarbonTextInput.Value), _inputModeValue);
                contentBuilder.AddAttribute(34, nameof(CarbonTextInput.ValueChanged), EventCallback.Factory.Create<string?>(this, HandleInputModeValueChanged));
                contentBuilder.AddAttribute(35, nameof(CarbonTextInput.UpdateOnInput), true);
                contentBuilder.AddAttribute(36, nameof(CarbonTextInput.HelperText), "Updates state on every input event.");
                contentBuilder.AddAttribute(37, nameof(CarbonTextInput.OnFocus), EventCallback.Factory.Create<FocusEventArgs>(this, HandleInputModeFocus));
                contentBuilder.AddAttribute(38, nameof(CarbonTextInput.OnBlur), EventCallback.Factory.Create<FocusEventArgs>(this, HandleInputModeBlur));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonTextInput>(40);
                contentBuilder.AddAttribute(41, nameof(CarbonTextInput.Id), "change-mode-input");
                contentBuilder.AddAttribute(42, nameof(CarbonTextInput.Label), "UpdateOnInput false length");
                contentBuilder.AddAttribute(43, nameof(CarbonTextInput.Value), _changeModeValue);
                contentBuilder.AddAttribute(44, nameof(CarbonTextInput.ValueChanged), EventCallback.Factory.Create<string?>(this, HandleChangeModeValueChanged));
                contentBuilder.AddAttribute(45, nameof(CarbonTextInput.UpdateOnInput), false);
                contentBuilder.AddAttribute(46, nameof(CarbonTextInput.HelperText), "Updates state on change/blur only.");
                contentBuilder.AddAttribute(47, nameof(CarbonTextInput.OnFocus), EventCallback.Factory.Create<FocusEventArgs>(this, HandleChangeModeFocus));
                contentBuilder.AddAttribute(48, nameof(CarbonTextInput.OnBlur), EventCallback.Factory.Create<FocusEventArgs>(this, HandleChangeModeBlur));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonSelect>(50);
                contentBuilder.AddAttribute(51, nameof(CarbonSelect.Id), "interactive-unit-select");
                contentBuilder.AddAttribute(52, nameof(CarbonSelect.Label), "Interactive unit label");
                contentBuilder.AddAttribute(53, nameof(CarbonSelect.Value), _selectedUnit);
                contentBuilder.AddAttribute(54, nameof(CarbonSelect.ValueChanged), EventCallback.Factory.Create<string?>(this, HandleSelectValueChanged));
                contentBuilder.AddAttribute(55, nameof(CarbonSelect.HelperText), "Select a unit to verify selection propagation.");
                contentBuilder.AddAttribute(56, nameof(CarbonSelect.OnFocus), EventCallback.Factory.Create<FocusEventArgs>(this, HandleSelectFocus));
                contentBuilder.AddAttribute(57, nameof(CarbonSelect.OnBlur), EventCallback.Factory.Create<FocusEventArgs>(this, HandleSelectBlur));
                contentBuilder.AddAttribute(58, nameof(CarbonSelect.ChildContent), (RenderFragment)(optionBuilder =>
                {
                    optionBuilder.OpenElement(59, "option");
                    optionBuilder.AddAttribute(60, "value", string.Empty);
                    optionBuilder.AddContent(61, "Select a unit");
                    optionBuilder.CloseElement();

                    optionBuilder.OpenElement(62, "option");
                    optionBuilder.AddAttribute(63, "value", "mm");
                    optionBuilder.AddContent(64, "Millimeters (mm)");
                    optionBuilder.CloseElement();

                    optionBuilder.OpenElement(65, "option");
                    optionBuilder.AddAttribute(66, "value", "cm");
                    optionBuilder.AddContent(67, "Centimeters (cm)");
                    optionBuilder.CloseElement();
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(70);
                contentBuilder.AddAttribute(71, "id", "interactive-primary-btn");
                contentBuilder.AddAttribute(72, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Primary);
                contentBuilder.AddAttribute(73, nameof(CarbonButton.OnClick), EventCallback.Factory.Create<MouseEventArgs>(this, HandlePrimaryButtonClick));
                contentBuilder.AddAttribute(74, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(75, "Primary action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(80);
                contentBuilder.AddAttribute(81, "id", "interactive-disabled-btn");
                contentBuilder.AddAttribute(82, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Secondary);
                contentBuilder.AddAttribute(83, nameof(CarbonButton.Disabled), true);
                contentBuilder.AddAttribute(84, nameof(CarbonButton.OnClick), EventCallback.Factory.Create<MouseEventArgs>(this, HandleDisabledButtonClick));
                contentBuilder.AddAttribute(85, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(86, "Disabled action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenElement(90, "dl");
                contentBuilder.AddAttribute(91, "id", "harness-state");
                contentBuilder.AddAttribute(97, "data-interactive", _isInteractive ? "true" : "false");
                foreach (var (id, value) in new (string Id, string Value)[]
                {
                    ("input-mode-value", _inputModeValue ?? string.Empty),
                    ("input-mode-focus-count", _inputModeFocusCount.ToString()),
                    ("input-mode-blur-count", _inputModeBlurCount.ToString()),
                    ("change-mode-value", _changeModeValue ?? string.Empty),
                    ("change-mode-focus-count", _changeModeFocusCount.ToString()),
                    ("change-mode-blur-count", _changeModeBlurCount.ToString()),
                    ("select-value", _selectedUnit ?? string.Empty),
                    ("select-focus-count", _selectFocusCount.ToString()),
                    ("select-blur-count", _selectBlurCount.ToString()),
                    ("button-click-count", _buttonClickCount.ToString()),
                    ("disabled-button-click-count", _disabledButtonClickCount.ToString()),
                    ("notification-visible", _notificationVisible ? "true" : "false"),
                    ("notification-dismiss-count", _notificationDismissCount.ToString())
                })
                {
                    contentBuilder.OpenElement(92, "dt");
                    contentBuilder.AddContent(93, id);
                    contentBuilder.CloseElement();

                    contentBuilder.OpenElement(94, "dd");
                    contentBuilder.AddAttribute(95, "id", $"state-{id}");
                    contentBuilder.AddContent(96, value);
                    contentBuilder.CloseElement();
                }
                contentBuilder.CloseElement();

                contentBuilder.CloseElement();
                contentBuilder.CloseElement();
            }));
            builder.CloseComponent();
        }

        private void HandleInputModeValueChanged(string? value)
        {
            _inputModeValue = value;
        }

        private void HandleInputModeFocus(FocusEventArgs _)
        {
            _inputModeFocusCount++;
        }

        private void HandleInputModeBlur(FocusEventArgs _)
        {
            _inputModeBlurCount++;
        }

        private void HandleChangeModeValueChanged(string? value)
        {
            _changeModeValue = value;
        }

        private void HandleChangeModeFocus(FocusEventArgs _)
        {
            _changeModeFocusCount++;
        }

        private void HandleChangeModeBlur(FocusEventArgs _)
        {
            _changeModeBlurCount++;
        }

        private void HandleSelectValueChanged(string? value)
        {
            _selectedUnit = value;
        }

        private void HandleSelectFocus(FocusEventArgs _)
        {
            _selectFocusCount++;
        }

        private void HandleSelectBlur(FocusEventArgs _)
        {
            _selectBlurCount++;
        }

        private void HandlePrimaryButtonClick(MouseEventArgs _)
        {
            _buttonClickCount++;
        }

        private void HandleDisabledButtonClick(MouseEventArgs _)
        {
            _disabledButtonClickCount++;
        }

        private void HandleNotificationDismiss()
        {
            _notificationVisible = false;
            _notificationDismissCount++;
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
                contentBuilder.AddAttribute(61, "id", "sample-btn-md");
                contentBuilder.AddAttribute(62, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Primary);
                contentBuilder.AddAttribute(63, nameof(CarbonButton.Size), CarbonButton.CarbonButtonSize.Medium);
                contentBuilder.AddAttribute(64, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(65, "Primary action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(70);
                contentBuilder.AddAttribute(71, "id", "sample-btn-sm");
                contentBuilder.AddAttribute(72, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Secondary);
                contentBuilder.AddAttribute(73, nameof(CarbonButton.Size), CarbonButton.CarbonButtonSize.Small);
                contentBuilder.AddAttribute(74, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(75, "Small action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(80);
                contentBuilder.AddAttribute(81, "id", "sample-btn-lg");
                contentBuilder.AddAttribute(82, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Tertiary);
                contentBuilder.AddAttribute(83, nameof(CarbonButton.Size), CarbonButton.CarbonButtonSize.Large);
                contentBuilder.AddAttribute(84, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(85, "Large action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.OpenComponent<CarbonButton>(90);
                contentBuilder.AddAttribute(91, nameof(CarbonButton.Kind), CarbonButton.CarbonButtonKind.Secondary);
                contentBuilder.AddAttribute(92, nameof(CarbonButton.Disabled), true);
                contentBuilder.AddAttribute(93, nameof(CarbonButton.ChildContent), (RenderFragment)(buttonBuilder =>
                {
                    buttonBuilder.AddContent(94, "Disabled action");
                }));
                contentBuilder.CloseComponent();

                contentBuilder.CloseElement();
                contentBuilder.CloseElement();
            }));
            builder.CloseComponent();
        }
    }
}
