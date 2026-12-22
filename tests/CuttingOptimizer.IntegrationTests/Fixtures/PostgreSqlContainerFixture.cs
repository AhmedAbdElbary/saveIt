using System.Diagnostics;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CuttingOptimizer.IntegrationTests.Fixtures;

public sealed class PostgreSqlContainerFixture : IAsyncLifetime
{
    public const string PinnedImage =
        "postgres:18.7-alpine@sha256:8b91ad9fee480dd9c050dd82285299bd6922db2a7cf19afb00fdb936ec561ce5";

    public static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultTeardownTimeout = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _startupTimeout;
    private readonly TimeSpan _operationTimeout;
    private readonly TimeSpan _teardownTimeout;
    private readonly string _image;
    private readonly string? _dockerEndpointOverride;
    private readonly Func<CancellationToken, Task>? _dockerProbe;

    private PostgreSqlContainer? _container;
    private NpgsqlDataSource? _adminDataSource;
    private string? _adminConnectionString;

    public PostgreSqlContainerFixture()
        : this(DefaultStartupTimeout, DefaultOperationTimeout, DefaultTeardownTimeout)
    {
    }

    internal PostgreSqlContainerFixture(
        TimeSpan startupTimeout,
        TimeSpan operationTimeout,
        TimeSpan teardownTimeout,
        string? dockerEndpointOverride = null,
        Func<CancellationToken, Task>? dockerProbe = null,
        string image = PinnedImage)
    {
        if (startupTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(startupTimeout), "Startup timeout must be positive.");
        }

        if (operationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(operationTimeout), "Operation timeout must be positive.");
        }

        if (teardownTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(teardownTimeout), "Teardown timeout must be positive.");
        }

        if (string.IsNullOrWhiteSpace(image))
        {
            throw new ArgumentException("Container image must be provided.", nameof(image));
        }

        _startupTimeout = startupTimeout;
        _operationTimeout = operationTimeout;
        _teardownTimeout = teardownTimeout;
        _dockerEndpointOverride = dockerEndpointOverride;
        _dockerProbe = dockerProbe;
        _image = image;
    }

    public string Image
    {
        get { return _image; }
    }

    public TimeSpan StartupTimeout
    {
        get { return _startupTimeout; }
    }

    public TimeSpan OperationTimeout
    {
        get { return _operationTimeout; }
    }

    public TimeSpan TeardownTimeout
    {
        get { return _teardownTimeout; }
    }

    public string AdminConnectionString
    {
        get { return EnsureStarted().ConnectionString; }
    }

    public NpgsqlDataSource AdminDataSource
    {
        get { return EnsureStarted().DataSource; }
    }

    public async Task InitializeAsync()
    {
        using var startupCts = new CancellationTokenSource(_startupTimeout);

        if (_dockerProbe is not null)
        {
            try
            {
                await _dockerProbe(startupCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw CreateDockerUnavailableException(_image, ex);
            }
        }

        PostgreSqlContainer? container = null;

        try
        {
            var password = Guid.NewGuid().ToString("N");
            var builder = new PostgreSqlBuilder(_image)
                .WithDatabase("postgres")
                .WithUsername("postgres")
                .WithPassword(password)
                .WithCleanUp(true);

            if (!string.IsNullOrWhiteSpace(_dockerEndpointOverride))
            {
                builder = builder.WithDockerEndpoint(_dockerEndpointOverride);
            }

            container = builder.Build();
            await container.StartAsync(startupCts.Token).ConfigureAwait(false);
            var connectionString = container.GetConnectionString();
            var dataSource = NpgsqlDataSource.Create(connectionString);

            try
            {
                await VerifyPostgreSql18Async(dataSource, startupCts.Token).ConfigureAwait(false);
            }
            catch
            {
                await dataSource.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _container = container;
            _adminConnectionString = connectionString;
            _adminDataSource = dataSource;
        }
        catch (Exception ex)
        {
            if (container is not null)
            {
                await SafeDisposeContainerAsync(container, _teardownTimeout).ConfigureAwait(false);
            }

            throw CreateDockerUnavailableException(_image, ex);
        }
    }

    public async Task<PostgresTestDatabase> CreateDatabaseAsync(
        TimeSpan? operationTimeout = null,
        CancellationToken cancellationToken = default)
    {
        var (connectionString, dataSource) = EnsureStarted();
        var effectiveTimeout = operationTimeout ?? _operationTimeout;

        return await PostgresTestDatabase.CreateAsync(
            dataSource,
            connectionString,
            effectiveTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task DisposeAsync()
    {
        var dataSource = _adminDataSource;
        var container = _container;
        _adminDataSource = null;
        _adminConnectionString = null;
        _container = null;

        if (dataSource is not null)
        {
            await dataSource.DisposeAsync().ConfigureAwait(false);
        }

        if (container is null)
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        using var teardownCts = new CancellationTokenSource(_teardownTimeout);
        try
        {
            await container.StopAsync(teardownCts.Token).ConfigureAwait(false);
        }
        finally
        {
            var remainingBudget = _teardownTimeout - stopwatch.Elapsed;
            var disposeTimeout = remainingBudget > TimeSpan.Zero
                ? remainingBudget
                : TimeSpan.FromMilliseconds(1);
            await DisposeWithTimeoutAsync(container, disposeTimeout).ConfigureAwait(false);
        }
    }

    public static string BuildDatabaseConnectionString(string baseConnectionString, string databaseName)
    {
        if (string.IsNullOrWhiteSpace(baseConnectionString))
        {
            throw new ArgumentException("Base connection string must be provided.", nameof(baseConnectionString));
        }

        PostgresTestDatabase.ValidateIdentifier(databaseName);
        var builder = new NpgsqlConnectionStringBuilder(baseConnectionString)
        {
            Database = databaseName
        };

        return builder.ConnectionString;
    }

    internal static async Task DisposeWithTimeoutAsync(IAsyncDisposable resource, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Teardown timeout must be positive.");
        }

        var disposeTask = resource.DisposeAsync().AsTask();
        if (disposeTask.IsCompleted)
        {
            await disposeTask.ConfigureAwait(false);
            return;
        }

        // Observe late faults if the background dispose outlives the timeout so no UnobservedTaskException escapes.
        _ = disposeTask.ContinueWith(
            static task => { _ = task.Exception; },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        using var timeoutCts = new CancellationTokenSource();
        var delayTask = Task.Delay(timeout, timeoutCts.Token);
        var completed = await Task.WhenAny(disposeTask, delayTask).ConfigureAwait(false);
        if (completed == disposeTask)
        {
            await timeoutCts.CancelAsync().ConfigureAwait(false);
            await disposeTask.ConfigureAwait(false);
            return;
        }

        throw new TimeoutException($"Resource disposal exceeded bounded timeout of {timeout}.");
    }

    internal static async Task SafeDisposeContainerAsync(IAsyncDisposable container, TimeSpan timeout)
    {
        try
        {
            await DisposeWithTimeoutAsync(container, timeout).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original startup failure while bounding cleanup wait.
        }
    }

    private static async Task VerifyPostgreSql18Async(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_setting('server_version_num')::int;";
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        var versionNumber = Convert.ToInt32(result);

        if (versionNumber < 180000)
        {
            throw new InvalidOperationException(
                $"Expected PostgreSQL 18 or newer (server_version_num >= 180000), but observed {versionNumber}.");
        }
    }

    private static InvalidOperationException CreateDockerUnavailableException(string image, Exception innerException)
    {
        return new InvalidOperationException(
            $"PostgreSQL 18 integration test fixture failed to start container '{image}'. " +
            "Docker Engine / Docker Desktop must be running and reachable; PostgreSQL integration tests never skip silently. " +
            "See docs/development.md for local setup.",
            innerException);
    }

    private (string ConnectionString, NpgsqlDataSource DataSource) EnsureStarted()
    {
        if (_adminConnectionString is null || _adminDataSource is null)
        {
            throw new InvalidOperationException(
                "PostgreSQL container fixture has not been initialized. Call InitializeAsync before requesting connections.");
        }

        return (_adminConnectionString, _adminDataSource);
    }
}
