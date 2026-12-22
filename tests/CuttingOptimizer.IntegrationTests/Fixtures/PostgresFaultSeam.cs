using System.Collections.Concurrent;
using Npgsql;

namespace CuttingOptimizer.IntegrationTests.Fixtures;

public sealed class PostgresFaultSeam
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<Func<Exception>>> _faultQueues =
        new(StringComparer.Ordinal);

    public void EnqueueTransientPostgresFault(
        string checkpoint,
        string sqlState = PostgresErrorCodes.SerializationFailure,
        string? message = null)
    {
        ValidateCheckpointName(checkpoint);
        if (string.IsNullOrWhiteSpace(sqlState))
        {
            throw new ArgumentException("SQLSTATE must be provided.", nameof(sqlState));
        }

        var errorMessage = string.IsNullOrWhiteSpace(message)
            ? $"Injected transient PostgreSQL fault at '{checkpoint}' (SQLSTATE {sqlState})."
            : message;

        EnqueueFault(
            checkpoint,
            () => new PostgresException(errorMessage, "ERROR", "ERROR", sqlState));
    }

    public void EnqueueConnectionFault(string checkpoint, string? message = null)
    {
        ValidateCheckpointName(checkpoint);

        var errorMessage = string.IsNullOrWhiteSpace(message)
            ? $"Injected PostgreSQL connection fault at '{checkpoint}'."
            : message;

        EnqueueFault(checkpoint, () => new NpgsqlException(errorMessage, new IOException(errorMessage)));
    }

    public void EnqueueFault(string checkpoint, Func<Exception> exceptionFactory)
    {
        ValidateCheckpointName(checkpoint);
        ArgumentNullException.ThrowIfNull(exceptionFactory);

        var queue = _faultQueues.GetOrAdd(checkpoint, static _ => new ConcurrentQueue<Func<Exception>>());
        queue.Enqueue(exceptionFactory);
    }

    public int PendingFaultCount(string checkpoint)
    {
        ValidateCheckpointName(checkpoint);

        if (_faultQueues.TryGetValue(checkpoint, out var queue))
        {
            return queue.Count;
        }

        return 0;
    }

    public void Clear()
    {
        _faultQueues.Clear();
    }

    public Task CheckpointAsync(string checkpoint, CancellationToken cancellationToken = default)
    {
        ValidateCheckpointName(checkpoint);
        cancellationToken.ThrowIfCancellationRequested();

        if (_faultQueues.TryGetValue(checkpoint, out var queue) && queue.TryDequeue(out var factory))
        {
            throw factory();
        }

        return Task.CompletedTask;
    }

    public async Task ExecuteAsync(
        string checkpoint,
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await CheckpointAsync(checkpoint, cancellationToken).ConfigureAwait(false);
        await operation(cancellationToken).ConfigureAwait(false);
    }

    public async Task<T> ExecuteAsync<T>(
        string checkpoint,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await CheckpointAsync(checkpoint, cancellationToken).ConfigureAwait(false);
        return await operation(cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateCheckpointName(string checkpoint)
    {
        if (string.IsNullOrWhiteSpace(checkpoint))
        {
            throw new ArgumentException("Fault checkpoint name must be provided.", nameof(checkpoint));
        }
    }
}

public sealed class DeterministicCheckpointBarrier
{
    private readonly int _participantCount;
    private readonly TaskCompletionSource<bool> _released =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    public DeterministicCheckpointBarrier(int participantCount)
    {
        if (participantCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(participantCount), "Participant count must be positive.");
        }

        _participantCount = participantCount;
    }

    public int ArrivedCount
    {
        get { return Volatile.Read(ref _arrived); }
    }

    public async Task SignalAndWaitAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Barrier wait timeout must be positive.");
        }

        var count = Interlocked.Increment(ref _arrived);
        if (count >= _participantCount)
        {
            _released.TrySetResult(true);
        }

        await _released.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
    }
}
