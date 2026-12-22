using System.Net.Sockets;
using CuttingOptimizer.IntegrationTests.Fixtures;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlFixtureTests
{
    private readonly PostgreSqlContainerFixture _fixture;

    public PostgreSqlFixtureTests(PostgreSqlContainerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Container_runs_real_postgresql_18_and_matches_pinned_version()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using var connection = await db.OpenConnectionAsync();

        await using var versionNumberCommand = connection.CreateCommand();
        versionNumberCommand.CommandText = "SELECT current_setting('server_version_num')::int;";
        var versionNumber = Convert.ToInt32(await versionNumberCommand.ExecuteScalarAsync());

        await using var versionTextCommand = connection.CreateCommand();
        versionTextCommand.CommandText = "SELECT version();";
        var versionText = Convert.ToString(await versionTextCommand.ExecuteScalarAsync());

        Assert.InRange(versionNumber, 180000, 189999);
        Assert.NotNull(versionText);
        Assert.StartsWith("PostgreSQL 18.", versionText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parallel_isolated_databases_prevent_cross_test_contamination()
    {
        var createTasks = await Task.WhenAll(
            _fixture.CreateDatabaseAsync(),
            _fixture.CreateDatabaseAsync());

        await using var dbA = createTasks[0];
        await using var dbB = createTasks[1];

        Assert.NotEqual(dbA.DatabaseName, dbB.DatabaseName);
        Assert.NotEqual(dbA.ConnectionString, dbB.ConnectionString);

        var barrier = new DeterministicCheckpointBarrier(2);
        var barrierTimeout = TimeSpan.FromSeconds(10);

        var taskA = Task.Run(async () =>
        {
            await using var connection = await dbA.OpenConnectionAsync();
            await ExecuteNonQueryAsync(
                connection,
                "CREATE TABLE public.fixture_items (id integer PRIMARY KEY, label text NOT NULL);");

            await barrier.SignalAndWaitAsync(barrierTimeout);

            await ExecuteNonQueryAsync(
                connection,
                "INSERT INTO public.fixture_items (id, label) VALUES (1, 'alpha');");

            return await ExecuteScalarStringAsync(
                connection,
                "SELECT label FROM public.fixture_items WHERE id = 1;");
        });

        var taskB = Task.Run(async () =>
        {
            await using var connection = await dbB.OpenConnectionAsync();
            await ExecuteNonQueryAsync(
                connection,
                "CREATE TABLE public.fixture_items (id integer PRIMARY KEY, label text NOT NULL);");

            await barrier.SignalAndWaitAsync(barrierTimeout);

            await ExecuteNonQueryAsync(
                connection,
                "INSERT INTO public.fixture_items (id, label) VALUES (1, 'beta');");

            return await ExecuteScalarStringAsync(
                connection,
                "SELECT label FROM public.fixture_items WHERE id = 1;");
        });

        var results = await Task.WhenAll(taskA, taskB);

        Assert.Equal("alpha", results[0]);
        Assert.Equal("beta", results[1]);
    }

    [Fact]
    public async Task Failed_database_creation_drops_a_database_the_server_already_committed()
    {
        string? createdName = null;

        var error = await Assert.ThrowsAsync<IOException>(() =>
            PostgresTestDatabase.CreateAsync(
                _fixture.AdminDataSource,
                _fixture.AdminConnectionString,
                _fixture.OperationTimeout,
                CancellationToken.None,
                async databaseName =>
                {
                    createdName = databaseName;
                    Assert.True(await DatabaseExistsAsync(databaseName));
                    throw new IOException("Connection lost after commit.");
                }));

        Assert.Equal("Connection lost after commit.", error.Message);
        Assert.NotNull(createdName);
        Assert.False(await DatabaseExistsAsync(createdName));
    }

    [Fact]
    public async Task Failed_database_creation_reports_both_errors_when_cleanup_also_fails()
    {
        var creationError = new IOException("Connection lost after commit.");
        await using var adminDataSource = NpgsqlDataSource.Create(_fixture.AdminConnectionString);

        var error = await Assert.ThrowsAsync<AggregateException>(() =>
            PostgresTestDatabase.CreateAsync(
                adminDataSource,
                _fixture.AdminConnectionString,
                _fixture.OperationTimeout,
                CancellationToken.None,
                async databaseName =>
                {
                    await using (var connection = await _fixture.AdminDataSource.OpenConnectionAsync())
                    {
                        await ExecuteNonQueryAsync(connection, $"DROP DATABASE \"{databaseName}\";");
                    }

                    await adminDataSource.DisposeAsync();
                    throw creationError;
                }));

        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.Same(creationError, error.InnerExceptions[0]);
    }

    [Fact]
    public async Task Transaction_rollback_scope_restores_prior_database_state()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using (var setupConnection = await db.OpenConnectionAsync())
        {
            await ExecuteNonQueryAsync(
                setupConnection,
                "CREATE TABLE public.tx_probe (id integer PRIMARY KEY, note text NOT NULL);");
            await ExecuteNonQueryAsync(
                setupConnection,
                "INSERT INTO public.tx_probe (id, note) VALUES (1, 'committed');");
        }

        await using (var explicitRollbackScope = await db.BeginTransactionScopeAsync())
        {
            await using var insertCommand = explicitRollbackScope.Connection.CreateCommand();
            insertCommand.Transaction = explicitRollbackScope.Transaction;
            insertCommand.CommandText = "INSERT INTO public.tx_probe (id, note) VALUES (2, 'explicit-rollback');";
            await insertCommand.ExecuteNonQueryAsync();

            await explicitRollbackScope.RollbackAsync();
        }

        await using (var implicitRollbackScope = await db.BeginTransactionScopeAsync())
        {
            await using var insertCommand = implicitRollbackScope.Connection.CreateCommand();
            insertCommand.Transaction = implicitRollbackScope.Transaction;
            insertCommand.CommandText = "INSERT INTO public.tx_probe (id, note) VALUES (3, 'implicit-rollback');";
            await insertCommand.ExecuteNonQueryAsync();
        }

        await using var verifyConnection = await db.OpenConnectionAsync();
        await using var countCommand = verifyConnection.CreateCommand();
        countCommand.CommandText = "SELECT COUNT(*) FROM public.tx_probe;";
        var rowCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync());

        Assert.Equal(1L, rowCount);
        Assert.Equal(
            "committed",
            await ExecuteScalarStringAsync(verifyConnection, "SELECT note FROM public.tx_probe WHERE id = 1;"));
    }

    [Fact]
    public async Task Reset_truncates_tables_and_restarts_identities_while_keeping_schema()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        await using (var connection = await db.OpenConnectionAsync())
        {
            await ExecuteNonQueryAsync(
                connection,
                """
                CREATE TABLE public.jobs_stub (
                    id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    name text NOT NULL
                );
                CREATE TABLE public.attempts_stub (
                    id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                    job_id integer NOT NULL REFERENCES public.jobs_stub (id)
                );
                INSERT INTO public.jobs_stub (name) VALUES ('first'), ('second');
                INSERT INTO public.attempts_stub (job_id) VALUES (1), (2);
                """);
        }

        await db.ResetAsync();

        await using (var verifyConnection = await db.OpenConnectionAsync())
        {
            await using var countCommand = verifyConnection.CreateCommand();
            countCommand.CommandText = "SELECT COUNT(*) FROM public.jobs_stub;";
            Assert.Equal(0L, Convert.ToInt64(await countCommand.ExecuteScalarAsync()));

            await using var reinsertCommand = verifyConnection.CreateCommand();
            reinsertCommand.CommandText = "INSERT INTO public.jobs_stub (name) VALUES ('after-reset') RETURNING id;";
            var nextId = Convert.ToInt32(await reinsertCommand.ExecuteScalarAsync());
            Assert.Equal(1, nextId);
        }
    }

    [Fact]
    public async Task Dispose_terminates_only_scoped_database_connections_and_drops_database_within_bound()
    {
        var dbA = await _fixture.CreateDatabaseAsync(operationTimeout: TimeSpan.FromSeconds(10));
        await using var dbB = await _fixture.CreateDatabaseAsync(operationTimeout: TimeSpan.FromSeconds(10));

        await using var activeConnectionB = await dbB.OpenConnectionAsync();
        await ExecuteNonQueryAsync(activeConnectionB, "CREATE TABLE public.sibling_guard (id integer PRIMARY KEY);");
        await ExecuteNonQueryAsync(activeConnectionB, "INSERT INTO public.sibling_guard (id) VALUES (42);");

        // Deliberately keep an open connection against dbA to verify bounded scoped termination on teardown.
        var danglingConnectionA = await dbA.OpenConnectionAsync();
        try
        {
            await ExecuteNonQueryAsync(danglingConnectionA, "SELECT 1;");

            var disposeTask = dbA.DisposeAsync().AsTask();
            var completed = await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromSeconds(15)));
            Assert.Same(disposeTask, completed);
            await disposeTask;
        }
        finally
        {
            await danglingConnectionA.DisposeAsync();
        }

        await using (var adminConnection = await _fixture.AdminDataSource.OpenConnectionAsync())
        await using (var existsCommand = adminConnection.CreateCommand())
        {
            existsCommand.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name);";
            existsCommand.Parameters.AddWithValue("name", dbA.DatabaseName);
            var exists = Convert.ToBoolean(await existsCommand.ExecuteScalarAsync());
            Assert.False(exists);
        }

        await using var checkBCommand = activeConnectionB.CreateCommand();
        checkBCommand.CommandText = "SELECT id FROM public.sibling_guard;";
        Assert.Equal(42, Convert.ToInt32(await checkBCommand.ExecuteScalarAsync()));
    }

    [Fact]
    public void Controlled_time_provider_advances_deterministically_and_rejects_rewind()
    {
        var start = new DateTimeOffset(2026, 12, 22, 8, 30, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);

        Assert.Equal(start, clock.GetUtcNow());
        Assert.Equal(TimeZoneInfo.Utc, clock.LocalTimeZone);

        var t0 = clock.GetTimestamp();
        var afterFiveSeconds = clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(start.AddSeconds(5), afterFiveSeconds);
        Assert.Equal(TimeSpan.FromSeconds(5), clock.GetElapsedTime(t0));

        var target = start.AddMinutes(1);
        Assert.Equal(target, clock.AdvanceTo(target));

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(start));

        Assert.Equal(start, clock.Reset(start));
        Assert.Equal(start, clock.GetUtcNow());
    }

    [Fact]
    public async Task Controlled_time_provider_drives_task_delay_and_cancellation_token_source_without_sleeping()
    {
        var clock = new ControlledTimeProvider();

        var delayTask = Task.Delay(TimeSpan.FromHours(1), clock);
        Assert.False(delayTask.IsCompleted);

        clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromTicks(1));
        Assert.False(delayTask.IsCompleted);

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(delayTask.IsCompletedSuccessfully);
        await delayTask;

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30), clock);
        Assert.False(cts.IsCancellationRequested);

        clock.Advance(TimeSpan.FromMinutes(29));
        Assert.False(cts.IsCancellationRequested);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(cts.IsCancellationRequested);
    }

    [Fact]
    public async Task Controlled_time_provider_handles_periodic_change_dispose_ordering_and_reentrancy()
    {
        var start = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var events = new List<string>();

        using var immediateTimer = clock.CreateTimer(
            _ => events.Add($"zero@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.Zero,
            period: Timeout.InfiniteTimeSpan);
        Assert.Equal(["zero@0"], events);

        ITimer? dynamicTimer = null;
        ITimer? targetToDispose = null;
        ITimer? targetToChange = null;

        using var periodicTimer = clock.CreateTimer(
            _ =>
            {
                var elapsed = (clock.GetUtcNow() - start).TotalSeconds;
                events.Add($"periodic@{elapsed:0}");

                if (elapsed == 10)
                {
                    dynamicTimer = clock.CreateTimer(
                        _ => events.Add($"dynamic@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
                        state: null,
                        dueTime: TimeSpan.FromSeconds(3),
                        period: Timeout.InfiniteTimeSpan);
                    targetToDispose?.Dispose();
                    targetToChange?.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
                }
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(10),
            period: TimeSpan.FromSeconds(10));

        targetToDispose = clock.CreateTimer(
            _ => events.Add($"disposed@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.FromSeconds(18),
            period: Timeout.InfiniteTimeSpan);

        targetToChange = clock.CreateTimer(
            _ => events.Add($"changed@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.FromSeconds(40),
            period: Timeout.InfiniteTimeSpan);

        using var infiniteTimer = clock.CreateTimer(
            _ => events.Add("infinite"),
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: TimeSpan.FromSeconds(1));

        clock.Advance(TimeSpan.FromSeconds(25));

        Assert.Equal(
            [
                "zero@0",
                "periodic@10",
                "dynamic@13",
                "changed@15",
                "periodic@20"
            ],
            events);

        dynamicTimer?.Dispose();
        await targetToDispose.DisposeAsync();
        Assert.False(targetToDispose.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan));

        periodicTimer.Dispose();
        Assert.False(periodicTimer.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)));

        clock.AdvanceTo(start.AddSeconds(60));
        Assert.Equal(5, events.Count);
    }

    [Fact]
    public async Task Controlled_time_provider_serializes_overlapping_advances_without_losing_elapsed_time()
    {
        var start = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var tenSecondDelay = Task.Delay(TimeSpan.FromSeconds(10), clock);

        var firstCallbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirstCallback = new ManualResetEventSlim(false);
        using var secondStarted = new ManualResetEventSlim(false);
        var secondResult = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var firstTimer = clock.CreateTimer(
            _ =>
            {
                firstCallbackEntered.TrySetResult();
                Assert.True(releaseFirstCallback.Wait(TimeSpan.FromSeconds(5)));
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(2),
            period: Timeout.InfiniteTimeSpan);

        var firstAdvance = Task.Run(() => clock.Advance(TimeSpan.FromSeconds(5)));
        await firstCallbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondThread = new Thread(() =>
        {
            secondStarted.Set();
            try
            {
                secondResult.SetResult(clock.Advance(TimeSpan.FromSeconds(5)));
            }
            catch (Exception ex)
            {
                secondResult.SetException(ex);
            }
        })
        {
            IsBackground = true
        };
        secondThread.Start();

        Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            Assert.True(SpinWait.SpinUntil(
                () => secondResult.Task.IsCompleted
                    || (secondThread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
                TimeSpan.FromSeconds(5)));

            Assert.False(secondResult.Task.IsCompleted);
        }
        finally
        {
            releaseFirstCallback.Set();
        }

        var results = await Task.WhenAll(firstAdvance, secondResult.Task).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(start.AddSeconds(5), results[0]);
        Assert.Equal(start.AddSeconds(10), results[1]);
        Assert.Equal(start.AddSeconds(10), clock.GetUtcNow());
        Assert.True(tenSecondDelay.IsCompletedSuccessfully);
        await tenSecondDelay;
    }

    [Fact]
    public void Controlled_time_provider_allows_reentrant_advance_and_cross_thread_zero_due_timer()
    {
        var start = new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var crossThreadZeroDueFired = 0;
        var crossThreadChangeZeroFired = 0;
        var resetCallbackSawTarget = false;

        using var changeableTimer = clock.CreateTimer(
            _ => Interlocked.Increment(ref crossThreadChangeZeroFired),
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);

        using var reentrantTimer = clock.CreateTimer(
            _ =>
            {
                // Re-entrant Advance and AdvanceTo on the same thread must not deadlock.
                clock.Advance(TimeSpan.FromSeconds(4));
                clock.AdvanceTo(start.AddSeconds(8));

                // Cross-thread zero-due CreateTimer/Change must not deadlock while Advance holds _advanceLock.
                var helper = Task.Run(() =>
                {
                    using var zeroTimer = clock.CreateTimer(
                        _ => Interlocked.Increment(ref crossThreadZeroDueFired),
                        state: null,
                        dueTime: TimeSpan.Zero,
                        period: Timeout.InfiniteTimeSpan);
                    Assert.True(changeableTimer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
                });

                Assert.True(helper.Wait(TimeSpan.FromSeconds(5)));
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(1),
            period: Timeout.InfiniteTimeSpan);

        var advanced = clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(start.AddSeconds(8), advanced);
        Assert.Equal(1, Volatile.Read(ref crossThreadZeroDueFired));
        Assert.Equal(1, Volatile.Read(ref crossThreadChangeZeroFired));

        var resetTarget = start.AddSeconds(2);
        using var resetTimer = clock.CreateTimer(
            _ =>
            {
                clock.Reset(resetTarget);
                resetCallbackSawTarget = clock.GetUtcNow() == resetTarget;
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(1),
            period: Timeout.InfiniteTimeSpan);

        var afterResetAdvance = clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(resetCallbackSawTarget);
        Assert.Equal(resetTarget, afterResetAdvance);
        Assert.Equal(resetTarget, clock.GetUtcNow());
    }

    [Fact]
    public void Controlled_time_provider_stops_zero_due_flush_after_reentrant_reset()
    {
        var start = new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var events = new List<string>();

        using var resetAtOneSecond = clock.CreateTimer(
            _ =>
            {
                events.Add($"reset@{(clock.GetUtcNow() - start).TotalSeconds:0}");
                clock.Reset(start);
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(1),
            period: Timeout.InfiniteTimeSpan);

        using var twoSecondTimer = clock.CreateTimer(
            _ => events.Add($"two@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.FromSeconds(2),
            period: Timeout.InfiniteTimeSpan);

        clock.Reset(start.AddSeconds(10));

        using var zeroDueTimer = clock.CreateTimer(
            _ => events.Add($"zero@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.Zero,
            period: Timeout.InfiniteTimeSpan);

        Assert.Equal(["reset@10", "zero@0"], events);
        Assert.Equal(start, clock.GetUtcNow());

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(["reset@10", "zero@0", "two@2"], events);

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(["reset@10", "zero@0", "two@2"], events);
    }

    [Fact]
    public void Controlled_time_provider_preserves_due_timer_after_reset_during_zero_due_flush()
    {
        var start = new DateTimeOffset(2026, 12, 22, 14, 30, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var events = new List<string>();

        using var resetToFiveSeconds = clock.CreateTimer(
            _ =>
            {
                events.Add($"reset@{(clock.GetUtcNow() - start).TotalSeconds:0}");
                clock.Reset(start.AddSeconds(5));
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(1),
            period: Timeout.InfiniteTimeSpan);

        using var threeSecondTimer = clock.CreateTimer(
            _ => events.Add($"three@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.FromSeconds(3),
            period: Timeout.InfiniteTimeSpan);

        clock.Reset(start.AddSeconds(10));

        using var zeroDueTimer = clock.CreateTimer(
            _ => events.Add($"zero@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.Zero,
            period: Timeout.InfiniteTimeSpan);

        Assert.Equal(["reset@10", "zero@5"], events);
        Assert.Equal(start.AddSeconds(5), clock.GetUtcNow());

        clock.Advance(TimeSpan.Zero);
        Assert.Equal(["reset@10", "zero@5", "three@5"], events);
    }

    [Fact]
    public void Controlled_time_provider_fires_zero_due_timer_once_when_callback_resets_then_advances()
    {
        var start = new DateTimeOffset(2026, 12, 22, 14, 45, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var events = new List<string>();

        using var resetThenAdvance = clock.CreateTimer(
            _ =>
            {
                events.Add("reset");
                clock.Reset(start);
                clock.Advance(TimeSpan.FromSeconds(10));
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(1),
            period: Timeout.InfiniteTimeSpan);

        clock.Reset(start.AddSeconds(10));

        using var zeroDueTimer = clock.CreateTimer(
            _ => events.Add($"zero@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.Zero,
            period: Timeout.InfiniteTimeSpan);

        Assert.Equal(["reset", "zero@10"], events);
    }

    [Fact]
    public void Controlled_time_provider_does_not_fire_disposed_or_changed_zero_due_timer_after_reset()
    {
        var start = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
        var clock = new ControlledTimeProvider(start);
        var events = new List<string>();
        using var zeroDueTimer = clock.CreateTimer(
            _ => events.Add("zero"),
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);

        using var resetAndDispose = clock.CreateTimer(
            _ =>
            {
                events.Add("reset-dispose");
                clock.Reset(start);
                zeroDueTimer.Dispose();
            },
            state: null,
            dueTime: TimeSpan.FromSeconds(1),
            period: Timeout.InfiniteTimeSpan);

        using var untouchedTimer = clock.CreateTimer(
            _ => events.Add($"two@{(clock.GetUtcNow() - start).TotalSeconds:0}"),
            state: null,
            dueTime: TimeSpan.FromSeconds(2),
            period: Timeout.InfiniteTimeSpan);

        clock.Reset(start.AddSeconds(10));

        Assert.True(zeroDueTimer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));

        Assert.Equal(["reset-dispose"], events);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(["reset-dispose", "two@2"], events);

        // Now verify Change(TimeSpan.Zero, ...) when the timer's own callback resets the clock.
        var changeEvents = new List<string>();
        var selfResetClock = new ControlledTimeProvider(start);
        using var selfResetTimer = selfResetClock.CreateTimer(
            _ =>
            {
                changeEvents.Add($"self@{(selfResetClock.GetUtcNow() - start).TotalSeconds:0}");
                selfResetClock.Reset(start);
            },
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);

        Assert.True(selfResetTimer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
        Assert.Equal(["self@0"], changeEvents);
        selfResetClock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(["self@0"], changeEvents);
    }

    [Fact]
    public void Controlled_time_provider_stops_periodic_timer_at_maximum_time()
    {
        var clock = new ControlledTimeProvider(DateTimeOffset.MaxValue.AddTicks(-1));
        var firings = 0;

        using var periodicTimer = clock.CreateTimer(
            _ =>
            {
                firings++;
                if (firings > 1)
                {
                    throw new InvalidOperationException("Periodic timer fired again at the maximum time.");
                }
            },
            state: null,
            dueTime: TimeSpan.FromTicks(1),
            period: TimeSpan.FromTicks(1));

        Assert.Equal(DateTimeOffset.MaxValue, clock.AdvanceTo(DateTimeOffset.MaxValue));
        Assert.Equal(DateTimeOffset.MaxValue, clock.Advance(TimeSpan.Zero));
        Assert.Equal(1, firings);
    }

    [Theory]
    [InlineData(false, "registration")]
    [InlineData(true, null)]
    public void Controlled_time_provider_runs_callbacks_in_the_registration_execution_context(
        bool suppressFlow,
        string? expectedValue)
    {
        var clock = new ControlledTimeProvider();
        var ambient = new AsyncLocal<string?>();
        var observed = new List<string?>();

        ITimer RegisterTimer(TimeSpan dueTime)
        {
            return clock.CreateTimer(
                _ =>
                {
                    observed.Add(ambient.Value);
                    ambient.Value = "callback";
                },
                state: null,
                dueTime,
                Timeout.InfiniteTimeSpan);
        }

        ambient.Value = "registration";
        ITimer timer;
        if (suppressFlow)
        {
            using (ExecutionContext.SuppressFlow())
            {
                timer = RegisterTimer(TimeSpan.FromSeconds(1));
            }
        }
        else
        {
            timer = RegisterTimer(TimeSpan.FromSeconds(1));
        }

        using (timer)
        {
            ambient.Value = "caller";
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal("caller", ambient.Value);

            timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            Assert.Equal("caller", ambient.Value);
        }

        Assert.Equal([expectedValue, expectedValue], observed);
    }

    [Fact]
    public async Task Postgres_fault_seam_injects_scripted_faults_and_recovers_on_subsequent_attempt()
    {
        await using var db = await _fixture.CreateDatabaseAsync();
        var faultSeam = new PostgresFaultSeam();
        const string checkpoint = "claim-commit";

        faultSeam.EnqueueTransientPostgresFault(checkpoint, PostgresErrorCodes.SerializationFailure);
        faultSeam.EnqueueConnectionFault(checkpoint);
        Assert.Equal(2, faultSeam.PendingFaultCount(checkpoint));

        var firstError = await Assert.ThrowsAsync<PostgresException>(() =>
            faultSeam.ExecuteAsync(checkpoint, async ct =>
            {
                await using var connection = await db.OpenConnectionAsync(ct);
                return 1;
            }));
        Assert.Equal(PostgresErrorCodes.SerializationFailure, firstError.SqlState);
        Assert.True(firstError.IsTransient);

        var connectionError = await Assert.ThrowsAsync<NpgsqlException>(() =>
            faultSeam.ExecuteAsync(checkpoint, async ct =>
            {
                await using var connection = await db.OpenConnectionAsync(ct);
                return 1;
            }));
        Assert.True(connectionError.IsTransient);
        Assert.IsType<IOException>(connectionError.InnerException);

        Assert.Equal(0, faultSeam.PendingFaultCount(checkpoint));

        var recoveredValue = await faultSeam.ExecuteAsync(checkpoint, async ct =>
        {
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 2026;";
            return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
        });

        Assert.Equal(2026, recoveredValue);

        var stalledBarrier = new DeterministicCheckpointBarrier(2);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            stalledBarrier.SignalAndWaitAsync(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task Unavailable_docker_throws_explicit_invalid_operation_exception_and_never_skips()
    {
        var probeFailingFixture = new PostgreSqlContainerFixture(
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            dockerProbe: _ => Task.FromException(new SocketException((int)SocketError.ConnectionRefused)));

        var probeException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => probeFailingFixture.InitializeAsync());
        Assert.Contains("PostgreSQL 18", probeException.Message, StringComparison.Ordinal);
        Assert.Contains("docs/development.md", probeException.Message, StringComparison.Ordinal);

        var unreachableEndpointFixture = new PostgreSqlContainerFixture(
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            dockerEndpointOverride: "tcp://127.0.0.1:1");

        var endpointException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => unreachableEndpointFixture.InitializeAsync());
        Assert.Contains("Docker", endpointException.Message, StringComparison.Ordinal);
        Assert.NotNull(endpointException.InnerException);
    }

    [Fact]
    public async Task Malformed_docker_endpoint_in_builder_throws_explicit_invalid_operation_exception()
    {
        var malformedEndpointFixture = new PostgreSqlContainerFixture(
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            dockerEndpointOverride: "not a valid docker endpoint uri");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => malformedEndpointFixture.InitializeAsync());
        Assert.Contains("PostgreSQL 18", exception.Message, StringComparison.Ordinal);
        Assert.Contains("docs/development.md", exception.Message, StringComparison.Ordinal);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public async Task Container_disposal_helpers_bound_stalled_disposal_and_observe_late_faults()
    {
        var releaseStall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalledResource = new StalledAsyncDisposable(releaseStall.Task);

        var disposeTask = PostgreSqlContainerFixture.DisposeWithTimeoutAsync(
            stalledResource,
            TimeSpan.FromMilliseconds(50));
        var completed = await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(disposeTask, completed);
        await Assert.ThrowsAsync<TimeoutException>(() => disposeTask);

        // SafeDisposeContainerAsync swallows the timeout/fault so original startup exceptions are preserved.
        var swallowTask = PostgreSqlContainerFixture.SafeDisposeContainerAsync(
            stalledResource,
            TimeSpan.FromMilliseconds(50));
        var swallowCompleted = await Task.WhenAny(swallowTask, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(swallowTask, swallowCompleted);
        await swallowTask;

        var unobservedRaised = false;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            unobservedRaised = true;
            args.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            releaseStall.SetException(new InvalidOperationException("Late disposal fault after timeout."));
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(unobservedRaised);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    private static async Task ExecuteNonQueryAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ExecuteScalarStringAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync());
    }

    private async Task<bool> DatabaseExistsAsync(string databaseName)
    {
        await using var connection = await _fixture.AdminDataSource.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @databaseName);";
        command.Parameters.AddWithValue("databaseName", databaseName);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private sealed class StalledAsyncDisposable : IAsyncDisposable
    {
        private readonly Task _waitTask;

        public StalledAsyncDisposable(Task waitTask)
        {
            _waitTask = waitTask;
        }

        public ValueTask DisposeAsync()
        {
            return new ValueTask(_waitTask);
        }
    }
}
