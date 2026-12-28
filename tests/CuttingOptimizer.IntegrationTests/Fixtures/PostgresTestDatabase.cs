using System.Data;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests.Fixtures;

public sealed class PostgresTestDatabase : IAsyncDisposable
{
    private readonly NpgsqlDataSource _adminDataSource;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeSpan _operationTimeout;
    private int _disposed;

    private PostgresTestDatabase(
        NpgsqlDataSource adminDataSource,
        string databaseName,
        string connectionString,
        NpgsqlDataSource dataSource,
        TimeSpan operationTimeout)
    {
        _adminDataSource = adminDataSource;
        _databaseName = databaseName;
        _connectionString = connectionString;
        _dataSource = dataSource;
        _operationTimeout = operationTimeout;
    }

    public string DatabaseName
    {
        get { return _databaseName; }
    }

    public string ConnectionString
    {
        get { return _connectionString; }
    }

    public NpgsqlDataSource DataSource
    {
        get { return _dataSource; }
    }

    public TimeSpan OperationTimeout
    {
        get { return _operationTimeout; }
    }

    internal static async Task<PostgresTestDatabase> CreateAsync(
        NpgsqlDataSource adminDataSource,
        string adminConnectionString,
        TimeSpan operationTimeout,
        CancellationToken cancellationToken,
        Func<string, Task>? afterCreateProbe = null)
    {
        if (operationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(operationTimeout), "Operation timeout must be positive.");
        }

        var databaseName = $"co_test_{Guid.NewGuid():N}";
        ValidateIdentifier(databaseName);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(operationTimeout);

        await using var adminConnection = await adminDataSource.OpenConnectionAsync(timeoutCts.Token).ConfigureAwait(false);

        try
        {
            // The server can commit CREATE DATABASE even when the client sees a failure, so it needs cleanup too.
            await using (var createCommand = adminConnection.CreateCommand())
            {
                createCommand.CommandText = $"CREATE DATABASE {QuoteIdentifier(databaseName)};";
                await createCommand.ExecuteNonQueryAsync(timeoutCts.Token).ConfigureAwait(false);
            }

            if (afterCreateProbe is not null)
            {
                await afterCreateProbe(databaseName).ConfigureAwait(false);
            }

            var connectionString = PostgreSqlContainerFixture.BuildDatabaseConnectionString(
                adminConnectionString,
                databaseName);
            var dataSource = NpgsqlDataSource.Create(connectionString);

            return new PostgresTestDatabase(
                adminDataSource,
                databaseName,
                connectionString,
                dataSource,
                operationTimeout);
        }
        catch (Exception creationException)
        {
            try
            {
                await DropDatabaseAsync(adminDataSource, databaseName, operationTimeout).ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    $"Creating test database '{databaseName}' failed, and so did its cleanup.",
                    creationException,
                    cleanupException);
            }

            throw;
        }
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_operationTimeout);

        return await _dataSource.OpenConnectionAsync(timeoutCts.Token).ConfigureAwait(false);
    }

    public async Task<PostgresTransactionScope> BeginTransactionScopeAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_operationTimeout);

        var connection = await _dataSource.OpenConnectionAsync(timeoutCts.Token).ConfigureAwait(false);
        try
        {
            var transaction = await connection.BeginTransactionAsync(isolationLevel, timeoutCts.Token).ConfigureAwait(false);
            return new PostgresTransactionScope(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_operationTimeout);

        await using var connection = await _dataSource.OpenConnectionAsync(timeoutCts.Token).ConfigureAwait(false);

        var qualifiedTables = new List<string>();
        await using (var listCommand = connection.CreateCommand())
        {
            listCommand.CommandText = """
                SELECT schemaname, tablename
                FROM pg_tables
                WHERE schemaname NOT IN ('pg_catalog', 'information_schema')
                  AND schemaname NOT LIKE 'pg_toast%'
                  AND schemaname NOT LIKE 'pg_temp_%'
                ORDER BY schemaname, tablename;
                """;

            await using var reader = await listCommand.ExecuteReaderAsync(timeoutCts.Token).ConfigureAwait(false);
            while (await reader.ReadAsync(timeoutCts.Token).ConfigureAwait(false))
            {
                var schemaName = reader.GetString(0);
                var tableName = reader.GetString(1);
                qualifiedTables.Add($"{QuoteArbitraryIdentifier(schemaName)}.{QuoteArbitraryIdentifier(tableName)}");
            }
        }

        if (qualifiedTables.Count == 0)
        {
            return;
        }

        await using var truncateCommand = connection.CreateCommand();
        truncateCommand.CommandText = $"TRUNCATE TABLE {string.Join(", ", qualifiedTables)} RESTART IDENTITY CASCADE;";
        await truncateCommand.ExecuteNonQueryAsync(timeoutCts.Token).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _dataSource.DisposeAsync().ConfigureAwait(false);
        await DropDatabaseAsync(_adminDataSource, _databaseName, _operationTimeout).ConfigureAwait(false);
    }

    public static void ValidateIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier) || identifier.Length > 63)
        {
            throw new ArgumentException("PostgreSQL test identifier must be 1 to 63 ASCII characters.", nameof(identifier));
        }

        var first = identifier[0];
        if (!IsLowerAsciiLetter(first) && first != '_')
        {
            throw new ArgumentException($"Invalid PostgreSQL identifier start character in '{identifier}'.", nameof(identifier));
        }

        for (var i = 1; i < identifier.Length; i++)
        {
            var ch = identifier[i];
            if (!IsLowerAsciiLetter(ch) && !IsAsciiDigit(ch) && ch != '_')
            {
                throw new ArgumentException($"Invalid PostgreSQL identifier character '{ch}' in '{identifier}'.", nameof(identifier));
            }
        }
    }

    private static async Task DropDatabaseAsync(
        NpgsqlDataSource adminDataSource,
        string databaseName,
        TimeSpan operationTimeout)
    {
        ValidateIdentifier(databaseName);

        using var timeoutCts = new CancellationTokenSource(operationTimeout);
        await using var adminConnection = await adminDataSource.OpenConnectionAsync(timeoutCts.Token).ConfigureAwait(false);

        // Terminate only connections targeting this test database so parallel scopes remain untouched.
        await using (var terminateCommand = adminConnection.CreateCommand())
        {
            terminateCommand.CommandText = """
                SELECT pg_terminate_backend(pid)
                FROM pg_stat_activity
                WHERE datname = @databaseName
                  AND pid <> pg_backend_pid();
                """;
            terminateCommand.Parameters.AddWithValue("databaseName", databaseName);
            await terminateCommand.ExecuteNonQueryAsync(timeoutCts.Token).ConfigureAwait(false);
        }

        await using (var dropCommand = adminConnection.CreateCommand())
        {
            dropCommand.CommandText = $"DROP DATABASE IF EXISTS {QuoteIdentifier(databaseName)};";
            await dropCommand.ExecuteNonQueryAsync(timeoutCts.Token).ConfigureAwait(false);
        }
    }

    private static string QuoteIdentifier(string identifier)
    {
        ValidateIdentifier(identifier);
        return $"\"{identifier}\"";
    }

    private static string QuoteArbitraryIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier) || identifier.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("PostgreSQL identifier cannot be null, empty, or contain NUL.", nameof(identifier));
        }

        return $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private static bool IsLowerAsciiLetter(char ch)
    {
        return ch >= 'a' && ch <= 'z';
    }

    private static bool IsAsciiDigit(char ch)
    {
        return ch >= '0' && ch <= '9';
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}

public sealed class PostgresTransactionScope : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private bool _completed;
    private int _disposed;

    internal PostgresTransactionScope(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public NpgsqlConnection Connection
    {
        get { return _connection; }
    }

    public NpgsqlTransaction Transaction
    {
        get { return _transaction; }
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (!_completed)
            {
                await _transaction.RollbackAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await _transaction.DisposeAsync().ConfigureAwait(false);
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
