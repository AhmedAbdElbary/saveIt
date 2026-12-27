using System.Net;
using System.Text.Json;
using CuttingOptimizer.IntegrationTests.Fixtures;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class HealthEndpointsTests
{
    private readonly PostgreSqlContainerFixture _fixture;

    public HealthEndpointsTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Health_live_returns_200_healthy_without_database_configuration()
    {
        await using var factory = CreateFactory(connectionString: null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        AssertExactStatus(body, "Healthy");
    }

    [Fact]
    public async Task Health_ready_returns_503_unhealthy_when_database_is_unconfigured()
    {
        await using var factory = CreateFactory(connectionString: null);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        AssertExactStatus(body, "Unhealthy");
        AssertNoSensitiveDetails(body, secretToken: null);
    }

    [Fact]
    public async Task Health_ready_returns_200_healthy_when_postgresql_18_is_reachable()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var factory = CreateFactory(db.ConnectionString);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        AssertExactStatus(body, "Healthy");
    }

    [Fact]
    public async Task Health_ready_returns_redacted_503_when_postgresql_is_unreachable()
    {
        const string secretSentinel = "SuperSecretSentinel_9f8e7d6c";
        var unreachableConnectionString =
            $"Host=127.0.0.1;Port=1;Database=unreachable_db;Username=probe_user;Password={secretSentinel};Timeout=1;Command Timeout=1";

        await using var factory = CreateFactory(unreachableConnectionString);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        AssertExactStatus(body, "Unhealthy");
        AssertNoSensitiveDetails(body, secretSentinel);
    }

    [Fact]
    public async Task Health_ready_returns_redacted_503_when_connection_string_is_malformed()
    {
        const string secretSentinel = "SuperSecretMalformed_1a2b3c4d";
        var malformedConnectionString = $"Host=localhost;Port=invalid;Username=probe_user;Password={secretSentinel}";

        await using var factory = CreateFactory(malformedConnectionString);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        AssertExactStatus(body, "Unhealthy");
        AssertNoSensitiveDetails(body, secretSentinel);
        Assert.DoesNotContain("localhost", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("invalid", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Secret_file_configuration_validates_missing_empty_and_valid_files()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"co-secret-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);

        try
        {
            var missingPath = Path.Combine(tempDirectory, "does-not-exist.txt");
            var missingConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["CO_CONNECTION_STRING_FILE"] = missingPath
            });
            Assert.Throws<InvalidOperationException>(() => Program.ResolveConnectionString(missingConfig));

            var emptyConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["CO_CONNECTION_STRING_FILE"] = "   "
            });
            Assert.Throws<InvalidOperationException>(() => Program.ResolveConnectionString(emptyConfig));

            var blankFilePath = Path.Combine(tempDirectory, "empty.txt");
            File.WriteAllText(blankFilePath, "\n  \r\n");
            var blankFileConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["CO_CONNECTION_STRING_FILE"] = blankFilePath
            });
            Assert.Throws<InvalidOperationException>(() => Program.ResolveConnectionString(blankFileConfig));

            var validFilePath = Path.Combine(tempDirectory, "conn.txt");
            File.WriteAllText(validFilePath, "Host=postgres;Port=5432;Database=co;Username=u;Password=p\n");
            var validConfig = BuildConfig(new Dictionary<string, string?>
            {
                ["CO_CONNECTION_STRING_FILE"] = validFilePath,
                ["ConnectionStrings:CuttingOptimizer"] = "Host=should-not-win"
            });
            Assert.Equal(
                "Host=postgres;Port=5432;Database=co;Username=u;Password=p",
                Program.ResolveConnectionString(validConfig));
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void Https_redirection_defaults_on_and_respects_explicit_disable_flag()
    {
        var defaultConfig = BuildConfig(new Dictionary<string, string?>());
        Assert.True(Program.ShouldUseHttpsRedirection(defaultConfig));

        var explicitlyEnabledConfig = BuildConfig(new Dictionary<string, string?>
        {
            ["CuttingOptimizer:DisableHttpsRedirection"] = "false"
        });
        Assert.True(Program.ShouldUseHttpsRedirection(explicitlyEnabledConfig));

        var explicitlyDisabledConfig = BuildConfig(new Dictionary<string, string?>
        {
            ["CuttingOptimizer:DisableHttpsRedirection"] = "true"
        });
        Assert.False(Program.ShouldUseHttpsRedirection(explicitlyDisabledConfig));

        var invalidConfig = BuildConfig(new Dictionary<string, string?>
        {
            ["CuttingOptimizer:DisableHttpsRedirection"] = "not-a-bool"
        });
        Assert.Throws<InvalidOperationException>(() => Program.ShouldUseHttpsRedirection(invalidConfig));
    }

    private static WebApplicationFactory<Program> CreateFactory(string? connectionString)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("AllowedHosts", "*");
            if (connectionString is not null)
            {
                // UseSetting applies before minimal-hosting top-level statements read builder.Configuration.
                builder.UseSetting("ConnectionStrings:CuttingOptimizer", connectionString);
            }
            builder.ConfigureServices(services =>
            {
                var workerDescriptors = services
                    .Where(static descriptor =>
                        descriptor.ServiceType == typeof(IHostedService)
                        && descriptor.ImplementationType?.Name == "DurableJobWorker")
                    .ToList();

                foreach (var descriptor in workerDescriptors)
                {
                    services.Remove(descriptor);
                }
            });
        });
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    private static void AssertExactStatus(string json, string expectedStatus)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Single(root.EnumerateObject());
        Assert.True(root.TryGetProperty("status", out var statusElement));
        Assert.Equal(expectedStatus, statusElement.GetString());
    }

    private static void AssertNoSensitiveDetails(string body, string? secretToken)
    {
        Assert.DoesNotContain("SELECT", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Connection", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Exception", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Npgsql", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("probe_user", body, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(secretToken))
        {
            Assert.DoesNotContain(secretToken, body, StringComparison.Ordinal);
        }
    }
}
