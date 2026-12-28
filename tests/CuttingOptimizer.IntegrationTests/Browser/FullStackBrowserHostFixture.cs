using System.Net;
using CuttingOptimizer.IntegrationTests.Fixtures;
using CuttingOptimizer.Web.Workers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;

namespace CuttingOptimizer.IntegrationTests.Browser;

/// <summary>
/// Full-stack Playwright fixture composing real PostgreSQL 18 (Testcontainers),
/// isolated per-test migrated databases, and real Kestrel hosts running <see cref="Program"/>
/// with the hosted <see cref="DurableJobWorker"/>. Never uses fake application services or silent skips.
/// </summary>
public sealed class FullStackBrowserHostFixture : IAsyncLifetime
{
    private PostgreSqlContainerFixture? _pgFixture;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public IBrowser Browser
    {
        get
        {
            if (_browser is null)
            {
                throw new InvalidOperationException(
                    "Playwright Chromium browser has not been initialized. Ensure InitializeAsync succeeded.");
            }

            return _browser;
        }
    }

    public async Task InitializeAsync()
    {
        var pgFixture = new PostgreSqlContainerFixture();
        try
        {
            await pgFixture.InitializeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Full-stack browser fixture requires Docker Engine / Docker Desktop to start PostgreSQL 18 " +
                $"({PostgreSqlContainerFixture.PinnedImage}). Full-stack browser tests never skip silently. " +
                "See docs/development.md for local setup.",
                ex);
        }

        _pgFixture = pgFixture;

        try
        {
            _playwright = await Playwright.CreateAsync().ConfigureAwait(false);
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Args = ["--no-sandbox", "--disable-dev-shm-usage"]
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                "Full-stack browser fixture failed to launch Playwright Chromium. " +
                "Install Chromium with 'pwsh tests/CuttingOptimizer.IntegrationTests/bin/Release/net10.0/playwright.ps1 install chromium' " +
                "(or '--with-deps chromium' on Linux CI). Full-stack browser tests never skip silently.",
                ex);
        }
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync().ConfigureAwait(false);
            _browser = null;
        }

        _playwright?.Dispose();
        _playwright = null;

        if (_pgFixture is not null)
        {
            await _pgFixture.DisposeAsync().ConfigureAwait(false);
            _pgFixture = null;
        }
    }

    public async Task<IsolatedFullStackSession> StartIsolatedAsync(
        bool enableWorker = true,
        IReadOnlyDictionary<string, string?>? configOverrides = null,
        Action<IServiceCollection>? configureServices = null,
        bool applyMigrations = true,
        CancellationToken cancellationToken = default)
    {
        var pgFixture = EnsurePostgreSql();
        var database = await pgFixture.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            if (applyMigrations)
            {
                await PersistedJobSeedBuilder.ApplyMigrationsAsync(database, cancellationToken).ConfigureAwait(false);
            }

            var factory = new RealKestrelFactory(
                database.ConnectionString,
                enableWorker,
                configOverrides,
                configureServices);
            var baseUrl = factory.StartAndGetBaseUrl();
            return new IsolatedFullStackSession(database, factory, baseUrl);
        }
        catch
        {
            await database.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public UnconfiguredHostSession StartUnconfiguredHost(
        IReadOnlyDictionary<string, string?>? configOverrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new RealKestrelFactory(
            connectionString: null,
            enableWorker: false,
            configOverrides,
            configureServices);
        var baseUrl = factory.StartAndGetBaseUrl();
        return new UnconfiguredHostSession(factory, baseUrl);
    }

    private PostgreSqlContainerFixture EnsurePostgreSql()
    {
        if (_pgFixture is null)
        {
            throw new InvalidOperationException(
                "Full-stack browser fixture PostgreSQL 18 container is not initialized.");
        }

        return _pgFixture;
    }

    public sealed class IsolatedFullStackSession : IAsyncDisposable
    {
        private readonly RealKestrelFactory _factory;

        internal IsolatedFullStackSession(
            PostgresTestDatabase database,
            RealKestrelFactory factory,
            string baseUrl)
        {
            Database = database;
            _factory = factory;
            BaseUrl = baseUrl;
        }

        public PostgresTestDatabase Database { get; }

        public string BaseUrl { get; }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync().ConfigureAwait(false);
            await Database.DisposeAsync().ConfigureAwait(false);
        }
    }

    public sealed class UnconfiguredHostSession : IAsyncDisposable
    {
        private readonly RealKestrelFactory _factory;

        internal UnconfiguredHostSession(RealKestrelFactory factory, string baseUrl)
        {
            _factory = factory;
            BaseUrl = baseUrl;
        }

        public string BaseUrl { get; }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal sealed class RealKestrelFactory : WebApplicationFactory<Program>
    {
        private static readonly object SecretFileEnvLock = new();

        private readonly string? _connectionString;
        private readonly bool _enableWorker;
        private readonly IReadOnlyDictionary<string, string?>? _configOverrides;
        private readonly Action<IServiceCollection>? _configureServices;
        private IHost? _kestrelHost;

        public RealKestrelFactory(
            string? connectionString,
            bool enableWorker,
            IReadOnlyDictionary<string, string?>? configOverrides,
            Action<IServiceCollection>? configureServices)
        {
            _connectionString = connectionString;
            _enableWorker = enableWorker;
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
            if (_connectionString is not null)
            {
                builder.UseSetting("ConnectionStrings:CuttingOptimizer", _connectionString);
            }

            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["TrustedOwnership:OwnerId"] = PersistedJobSeedBuilder.DefaultOwner
                };

                if (_connectionString is not null)
                {
                    settings["ConnectionStrings:CuttingOptimizer"] = _connectionString;
                }
                else
                {
                    settings["ConnectionStrings:CuttingOptimizer"] = string.Empty;
                }

                var hasSecretFileOverride = false;
                if (_configOverrides is not null)
                {
                    foreach (var pair in _configOverrides)
                    {
                        settings[pair.Key] = pair.Value;
                        if (string.Equals(pair.Key, "CO_CONNECTION_STRING_FILE", StringComparison.OrdinalIgnoreCase))
                        {
                            hasSecretFileOverride = true;
                        }
                    }
                }

                config.AddInMemoryCollection(settings);

                if (!hasSecretFileOverride)
                {
                    config.Add(new ClearKeyConfigurationSource("CO_CONNECTION_STRING_FILE"));
                }
            });

            builder.ConfigureServices(services =>
            {
                if (!_enableWorker)
                {
                    var workers = services
                        .Where(static d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(DurableJobWorker))
                        .ToList();
                    foreach (var worker in workers)
                    {
                        services.Remove(worker);
                    }
                }

                _configureServices?.Invoke(services);
            });
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var hasSecretFileOverride = _configOverrides?.Keys.Any(
                static key => string.Equals(key, "CO_CONNECTION_STRING_FILE", StringComparison.OrdinalIgnoreCase)) == true;

            if (!hasSecretFileOverride)
            {
                // Clear inherited secret-file config in host configuration before Program resolves the connection string.
                builder.ConfigureHostConfiguration(config =>
                {
                    config.Add(new ClearKeyConfigurationSource("CO_CONNECTION_STRING_FILE"));
                });
            }

            IHost? testHost = null;
            IHost? kestrelHost = null;
            try
            {
                if (hasSecretFileOverride)
                {
                    testHost = builder.Build();
                    builder.ConfigureWebHost(webHostBuilder =>
                    {
                        webHostBuilder.UseKestrel(options =>
                        {
                            options.Listen(IPAddress.Loopback, 0);
                        });
                    });

                    kestrelHost = builder.Build();
                }
                else
                {
                    // WebApplication.CreateBuilder re-adds process environment variables before ConfigureAppConfiguration runs,
                    // so temporarily clear CO_CONNECTION_STRING_FILE while Program executes top-level startup.
                    lock (SecretFileEnvLock)
                    {
                        var previousSecretFile = Environment.GetEnvironmentVariable("CO_CONNECTION_STRING_FILE");
                        Environment.SetEnvironmentVariable("CO_CONNECTION_STRING_FILE", null);
                        try
                        {
                            testHost = builder.Build();
                            builder.ConfigureWebHost(webHostBuilder =>
                            {
                                webHostBuilder.UseKestrel(options =>
                                {
                                    options.Listen(IPAddress.Loopback, 0);
                                });
                            });

                            kestrelHost = builder.Build();
                        }
                        finally
                        {
                            Environment.SetEnvironmentVariable("CO_CONNECTION_STRING_FILE", previousSecretFile);
                        }
                    }
                }

                kestrelHost.Start();
                _kestrelHost = kestrelHost;
                return testHost;
            }
            catch
            {
                kestrelHost?.Dispose();
                testHost?.Dispose();
                throw;
            }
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

    private sealed class ClearKeyConfigurationSource : IConfigurationSource
    {
        private readonly string _key;

        public ClearKeyConfigurationSource(string key)
        {
            _key = key;
        }

        public IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            return new ClearKeyConfigurationProvider(_key);
        }
    }

    private sealed class ClearKeyConfigurationProvider : ConfigurationProvider
    {
        private readonly string _key;

        public ClearKeyConfigurationProvider(string key)
        {
            _key = key;
        }

        public override bool TryGet(string key, out string? value)
        {
            if (string.Equals(key, _key, StringComparison.OrdinalIgnoreCase))
            {
                value = null;
                return true;
            }

            value = null;
            return false;
        }
    }
}
