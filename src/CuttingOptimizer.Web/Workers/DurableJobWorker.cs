using CuttingOptimizer.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CuttingOptimizer.Web.Workers;

/// <summary>
/// Single-replica hosted background worker polling persisted queued jobs every 1 second and
/// executing at most one bounded attempt at a time using per-cycle DI scopes.
/// </summary>
public sealed class DurableJobWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DurableJobWorker> _logger;

    public DurableJobWorker(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<DurableJobWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hasRunStartupRecovery = false;
        long lastRecoveryTimestamp = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            if (ShouldRunRecovery(hasRunStartupRecovery, lastRecoveryTimestamp))
            {
                var recoverySucceeded = false;
                try
                {
                    var recoveryResult = await ExecuteRecoveryPassAsync(stoppingToken).ConfigureAwait(false);
                    LogRecoveryResult(recoveryResult);
                    hasRunStartupRecovery = true;
                    recoverySucceeded = true;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unhandled error while reconciling expired or interrupted durable cutting optimization jobs.");
                }
                finally
                {
                    lastRecoveryTimestamp = _timeProvider.GetTimestamp();
                }

                if (stoppingToken.IsCancellationRequested)
                {
                    return;
                }

                if (!recoverySucceeded)
                {
                    if (!await DelayForNextPollAsync(stoppingToken).ConfigureAwait(false))
                    {
                        return;
                    }

                    continue;
                }
            }

            JobExecutionCycleResult? result = null;
            try
            {
                result = await ExecuteSingleCycleAsync(stoppingToken).ConfigureAwait(false);
                LogCycleResult(result);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error while polling or executing durable cutting optimization job.");
            }

            if (ShouldWaitBeforeNextPoll(result))
            {
                if (!await DelayForNextPollAsync(stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
    }

    private bool ShouldRunRecovery(bool hasRunStartupRecovery, long lastRecoveryTimestamp)
    {
        if (!hasRunStartupRecovery)
        {
            return true;
        }

        return _timeProvider.GetElapsedTime(lastRecoveryTimestamp) >= JobRecoveryCoordinator.PeriodicRecoveryInterval;
    }

    private async Task<JobRecoveryPassResult> ExecuteRecoveryPassAsync(CancellationToken stoppingToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var coordinator = scope.ServiceProvider.GetRequiredService<JobRecoveryCoordinator>();
        return await coordinator.RecoverPendingAsync(stoppingToken).ConfigureAwait(false);
    }

    private async Task<bool> DelayForNextPollAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Use a fresh delay per idle/failed cycle so slow failures still get a full cooldown.
            await Task.Delay(JobExecutionPolicy.WorkerPollInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private void LogRecoveryResult(JobRecoveryPassResult result)
    {
        if (result.HasRecoveredAny)
        {
            _logger.LogInformation(
                "Durable worker recovery pass found {CandidatesFound} job(s): finalized {FinalizedCount}, scheduled retry for {RetryCount}, exhausted {ExhaustedCount}, skipped {SkippedCount}, failed {FailureCount}.",
                result.CandidatesFound,
                result.FinalizedInterruptionCount,
                result.RetryScheduledCount,
                result.ExhaustedAndFailedCount,
                result.SkippedCount,
                result.Failures.Count);
        }

        for (var i = 0; i < result.Failures.Count; i++)
        {
            var failure = result.Failures[i];
            _logger.LogError(
                failure.Error,
                "Durable worker recovery failed for job {JobId}; skipping candidate for this pass.",
                failure.JobId);
        }
    }

    private async Task<JobExecutionCycleResult> ExecuteSingleCycleAsync(CancellationToken stoppingToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<JobAttemptExecutor>();
        return await executor.ExecuteNextAsync(stoppingToken).ConfigureAwait(false);
    }

    private void LogCycleResult(JobExecutionCycleResult result)
    {
        switch (result.Outcome)
        {
            case JobExecutionCycleOutcome.NoJobAvailable:
                return;

            case JobExecutionCycleOutcome.StartPersistenceFailed:
            case JobExecutionCycleOutcome.FinalizationPersistenceFailed:
                _logger.LogError(
                    result.Error,
                    "Durable worker cycle {Outcome} for job {JobId} attempt {AttemptId} fence {FenceToken}: {Detail}",
                    result.Outcome,
                    result.JobId,
                    result.AttemptId,
                    result.FenceToken,
                    result.Detail);
                return;

            case JobExecutionCycleOutcome.LeaseOwnershipLost:
            case JobExecutionCycleOutcome.StartRejected:
            case JobExecutionCycleOutcome.InfrastructureInterrupted:
            case JobExecutionCycleOutcome.StoppedBeforeStart:
                _logger.LogWarning(
                    result.Error,
                    "Durable worker cycle {Outcome} for job {JobId} attempt {AttemptId} fence {FenceToken}: {Detail}",
                    result.Outcome,
                    result.JobId,
                    result.AttemptId,
                    result.FenceToken,
                    result.Detail);
                return;

            default:
                _logger.LogInformation(
                    "Durable worker cycle {Outcome} for job {JobId} attempt {AttemptId} fence {FenceToken}: {Detail}",
                    result.Outcome,
                    result.JobId,
                    result.AttemptId,
                    result.FenceToken,
                    result.Detail);
                return;
        }
    }

    private static bool ShouldWaitBeforeNextPoll(JobExecutionCycleResult? result)
    {
        if (result is null)
        {
            return true;
        }

        return result.Outcome is JobExecutionCycleOutcome.NoJobAvailable
            or JobExecutionCycleOutcome.StartPersistenceFailed
            or JobExecutionCycleOutcome.FinalizationPersistenceFailed;
    }
}
