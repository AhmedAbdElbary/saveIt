using CuttingOptimizer.IntegrationTests.Fixtures;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

/// <summary>
/// Deterministic PostgreSQL 18 advisory-lock triggers and lock-wait observation helpers
/// scoped exclusively inside an isolated per-test <see cref="PostgresTestDatabase"/>.
/// </summary>
public static class PostgresBarrierHelpers
{
    public static async Task AcquireAdvisoryLockAsync(
        NpgsqlConnection connection,
        long advisoryLockKey,
        CancellationToken cancellationToken = default)
    {
        await ExecAsync(
            connection,
            transaction: null,
            "SELECT pg_advisory_lock(@key);",
            cancellationToken,
            ("key", advisoryLockKey)).ConfigureAwait(false);
    }

    public static async Task ReleaseAdvisoryLockAsync(
        NpgsqlConnection connection,
        long advisoryLockKey,
        CancellationToken cancellationToken = default)
    {
        await ExecAsync(
            connection,
            transaction: null,
            "SELECT pg_advisory_unlock(@key);",
            cancellationToken,
            ("key", advisoryLockKey)).ConfigureAwait(false);
    }

    public static async Task InstallAdvisoryPauseTriggerAsync(
        PostgresTestDatabase database,
        string tableName,
        string triggerName,
        string functionName,
        string timingAndEvent,
        long advisoryLockKey,
        string? whenClause = null,
        CancellationToken cancellationToken = default)
    {
        PostgresTestDatabase.ValidateIdentifier(tableName);
        PostgresTestDatabase.ValidateIdentifier(triggerName);
        PostgresTestDatabase.ValidateIdentifier(functionName);

        var optionalWhen = string.IsNullOrWhiteSpace(whenClause)
            ? string.Empty
            : $"WHEN ({whenClause})";

        var sql = $"""
            CREATE OR REPLACE FUNCTION public.{functionName}()
            RETURNS trigger AS $$
            BEGIN
                PERFORM pg_advisory_lock({advisoryLockKey});
                PERFORM pg_advisory_unlock({advisoryLockKey});
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            DROP TRIGGER IF EXISTS {triggerName} ON public.{tableName};

            CREATE TRIGGER {triggerName}
            {timingAndEvent} ON public.{tableName}
            FOR EACH ROW
            {optionalWhen}
            EXECUTE FUNCTION public.{functionName}();
            """;

        await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await ExecAsync(conn, transaction: null, sql, cancellationToken).ConfigureAwait(false);
    }

    public static async Task DropTriggerAndFunctionAsync(
        PostgresTestDatabase database,
        string tableName,
        string triggerName,
        string functionName,
        CancellationToken cancellationToken = default)
    {
        PostgresTestDatabase.ValidateIdentifier(tableName);
        PostgresTestDatabase.ValidateIdentifier(triggerName);
        PostgresTestDatabase.ValidateIdentifier(functionName);

        var sql = $"""
            DROP TRIGGER IF EXISTS {triggerName} ON public.{tableName};
            DROP FUNCTION IF EXISTS public.{functionName}();
            """;

        await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await ExecAsync(conn, transaction: null, sql, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until a PostgreSQL backend in the isolated test database is blocked waiting
    /// to acquire the specified 64-bit session advisory lock, returning its backend PID.
    /// </summary>
    public static async Task<int> WaitForAdvisoryLockWaiterAsync(
        PostgresTestDatabase database,
        long advisoryLockKey,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.Add(timeout);

        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT l.pid
                FROM pg_locks l
                JOIN pg_database d ON d.oid = l.database
                WHERE d.datname = current_database()
                  AND l.locktype = 'advisory'
                  AND l.granted = FALSE
                  AND l.objsubid = 1
                  AND l.classid = ((@lockKey >> 32) & 4294967295)::oid
                  AND l.objid = (@lockKey & 4294967295)::oid
                ORDER BY l.pid ASC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("lockKey", advisoryLockKey);

            var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is int pid)
            {
                return pid;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for PostgreSQL backend waiting on advisory lock {advisoryLockKey}.");
    }

    /// <summary>
    /// Waits until a specific PostgreSQL backend PID disconnects (e.g., after killing its owning process),
    /// proving PostgreSQL rolled back any uncommitted transaction held by that session.
    /// </summary>
    public static async Task WaitForBackendExitAsync(
        PostgresTestDatabase database,
        int backendPid,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT EXISTS (
                    SELECT 1
                    FROM pg_stat_activity
                    WHERE datname = current_database()
                      AND pid = @pid
                );
                """;
            cmd.Parameters.AddWithValue("pid", backendPid);

            var stillPresent = (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
            if (!stillPresent)
            {
                return;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for PostgreSQL backend PID {backendPid} to disconnect.");
    }

    /// <summary>
    /// Waits until a PostgreSQL backend in the isolated test database is blocked on a specific lock event
    /// and query fragment, returning the blocked backend PID.
    /// </summary>
    public static async Task<int> WaitForLockWaitAsync(
        PostgresTestDatabase database,
        string expectedWaitEvent,
        string queryFragment,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT pid
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid <> pg_backend_pid()
                  AND state = 'active'
                  AND wait_event_type = 'Lock'
                  AND wait_event = @waitEvent
                  AND query ILIKE @pattern
                ORDER BY pid ASC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("waitEvent", expectedWaitEvent);
            cmd.Parameters.AddWithValue("pattern", $"%{queryFragment}%");

            var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (result is int pid)
            {
                return pid;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"Timed out waiting for PostgreSQL lock wait '{expectedWaitEvent}' matching '{queryFragment}'.");
    }

    /// <summary>
    /// Checks immediately whether the specified PostgreSQL backend PID is still blocked waiting
    /// to acquire the given 64-bit session advisory lock.
    /// </summary>
    public static async Task<bool> IsBackendWaitingOnAdvisoryLockAsync(
        PostgresTestDatabase database,
        int backendPid,
        long advisoryLockKey,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM pg_locks l
                JOIN pg_database d ON d.oid = l.database
                WHERE d.datname = current_database()
                  AND l.pid = @backendPid
                  AND l.locktype = 'advisory'
                  AND l.granted = FALSE
                  AND l.objsubid = 1
                  AND l.classid = ((@lockKey >> 32) & 4294967295)::oid
                  AND l.objid = (@lockKey & 4294967295)::oid
            );
            """;
        cmd.Parameters.AddWithValue("backendPid", backendPid);
        cmd.Parameters.AddWithValue("lockKey", advisoryLockKey);

        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    /// <summary>
    /// Waits until at least <paramref name="expectedCount"/> distinct backends are blocked on PostgreSQL
    /// INSERT conflict locks (<c>transactionid</c>, <c>tuple</c>, or <c>speculative token</c>) matching
    /// the given query fragment.
    /// </summary>
    public static async Task WaitForInsertLockWaitCountAsync(
        PostgresTestDatabase database,
        string queryFragment,
        int expectedCount,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid <> pg_backend_pid()
                  AND state = 'active'
                  AND wait_event_type = 'Lock'
                  AND wait_event IN ('transactionid', 'tuple', 'speculative token')
                  AND query ILIKE @pattern;
                """;
            cmd.Parameters.AddWithValue("pattern", $"%{queryFragment}%");

            var count = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            if (count >= expectedCount)
            {
                return;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"Timed out waiting for {expectedCount} PostgreSQL INSERT lock waiter(s) matching '{queryFragment}'.");
    }

    /// <summary>
    /// Waits until at least <paramref name="expectedCount"/> distinct backends are blocked on PostgreSQL
    /// row locks (<c>transactionid</c> or queued <c>tuple</c>) matching the given query fragment.
    /// </summary>
    public static async Task WaitForRowLockWaitCountAsync(
        PostgresTestDatabase database,
        string queryFragment,
        int expectedCount,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (DateTime.UtcNow < deadline)
        {
            await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM pg_stat_activity
                WHERE datname = current_database()
                  AND pid <> pg_backend_pid()
                  AND state = 'active'
                  AND wait_event_type = 'Lock'
                  AND wait_event IN ('transactionid', 'tuple')
                  AND query ILIKE @pattern;
                """;
            cmd.Parameters.AddWithValue("pattern", $"%{queryFragment}%");

            var count = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            if (count >= expectedCount)
            {
                return;
            }

            await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"Timed out waiting for {expectedCount} PostgreSQL row-lock waiter(s) matching '{queryFragment}'.");
    }

    /// <summary>
    /// Explicitly backdates an active attempt lease inside the isolated test database to simulate
    /// lease expiration after a real child-process crash without sleeping for the 30-second lease window.
    /// </summary>
    public static async Task ExpireActiveLeaseAsync(
        PostgresTestDatabase database,
        Guid jobId,
        DateTime expiredAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (expiredAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Expired lease timestamp must be UTC.", nameof(expiredAtUtc));
        }

        await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE public.jobs
            SET lease_expires_at_utc = @expiredAtUtc
            WHERE job_id = @jobId
              AND active_attempt_id IS NOT NULL;
            """;
        cmd.Parameters.AddWithValue("expiredAtUtc", expiredAtUtc);
        cmd.Parameters.AddWithValue("jobId", jobId);

        var updated = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (updated != 1)
        {
            throw new InvalidOperationException($"Expected 1 active job row to expire for job '{jobId}', updated {updated}.");
        }
    }

    public static async Task ExecAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        CancellationToken cancellationToken = default,
        params (string Name, object Value)[] parameters)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
