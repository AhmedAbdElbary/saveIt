using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Optimization;

/// <summary>
/// Enforces deterministic evaluation budgets, monotonic cooperative deadlines, and
/// cancellation checks across both seed generation and local-improvement search.
/// </summary>
internal sealed class SearchBudgetController : ISeedSearchCheckpoint
{
    private readonly EffectiveExecutionLimits _effectiveLimits;
    private readonly TimeProvider _timeProvider;
    private readonly long _startTimestamp;
    private readonly CancellationToken _cancellationToken;
    private readonly bool _cooperativeYield;
    private int _batchSize;
    private long _evaluationsUsed;
    private SolverTerminationReason? _stopReason;
    private SearchCheckpointEvent? _lastCheckpoint;

    public SearchBudgetController(
        EffectiveExecutionLimits effectiveLimits,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        bool cooperativeYield = false)
    {
        ArgumentNullException.ThrowIfNull(effectiveLimits);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _effectiveLimits = effectiveLimits;
        _timeProvider = timeProvider;
        _startTimestamp = timeProvider.GetTimestamp();
        _cancellationToken = cancellationToken;
        _cooperativeYield = cooperativeYield;
    }

    public long EvaluationsUsed
    {
        get
        {
            return _evaluationsUsed;
        }
    }

    public long WorkBudget
    {
        get
        {
            return _effectiveLimits.CandidateEvaluations;
        }
    }

    public SolverTerminationReason? StopReason
    {
        get
        {
            return _stopReason;
        }
    }

    public SearchCheckpointEvent? LastCheckpoint
    {
        get
        {
            return _lastCheckpoint;
        }
    }

    public SeedCheckpointSignal Check(SeedCheckpointEvent checkpoint)
    {
        var (stage, consumesEvaluation) = MapSeedStage(checkpoint.Stage);
        var stop = CheckInternal(stage, consumesEvaluation, checkpoint.SeedKind);
        return MapStopToSeedSignal(stop);
    }

    public SolverTerminationReason? CheckStage(SearchCheckpointStage stage)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), "Search checkpoint stage must be a defined value.");
        }

        return CheckInternal(stage, consumesEvaluation: false, seedKind: null);
    }

    public SolverTerminationReason? CheckEvaluation(SearchCheckpointStage stage)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), "Search checkpoint stage must be a defined value.");
        }

        return CheckInternal(stage, consumesEvaluation: true, seedKind: null);
    }

    public ValueTask YieldIfDueAsync()
    {
        if (!_cooperativeYield || ++_batchSize < 1024)
        {
            return ValueTask.CompletedTask;
        }

        _batchSize = 0;
        return YieldAsync();
    }

    public static T RequireCompleted<T>(ValueTask<T> operation)
    {
        if (!operation.IsCompleted)
        {
            throw new InvalidOperationException("Synchronous search must not suspend.");
        }

        return operation.GetAwaiter().GetResult();
    }

    private static async ValueTask YieldAsync()
    {
        await Task.Yield();
        // Let browser input run, then let the next checkpoint report cancellation as a solver outcome.
        await Task.Delay(1);
    }

    private SolverTerminationReason? CheckInternal(
        SearchCheckpointStage stage,
        bool consumesEvaluation,
        SeedCandidateKind? seedKind)
    {
        if (_stopReason.HasValue)
        {
            return _stopReason.Value;
        }

        if (_cancellationToken.IsCancellationRequested)
        {
            return LatchStop(SolverTerminationReason.Cancelled, stage, seedKind);
        }

        if (_timeProvider.GetElapsedTime(_startTimestamp) >= _effectiveLimits.ExecutionTime)
        {
            return LatchStop(SolverTerminationReason.TimedOut, stage, seedKind);
        }

        if (_evaluationsUsed >= _effectiveLimits.CandidateEvaluations)
        {
            return LatchStop(SolverTerminationReason.WorkBudgetExhausted, stage, seedKind);
        }

        if (consumesEvaluation)
        {
            _evaluationsUsed = checked(_evaluationsUsed + 1);
        }

        _lastCheckpoint = new SearchCheckpointEvent(stage, _evaluationsUsed, seedKind);
        return null;
    }

    private SolverTerminationReason LatchStop(
        SolverTerminationReason reason,
        SearchCheckpointStage stage,
        SeedCandidateKind? seedKind)
    {
        _stopReason = reason;
        _lastCheckpoint = new SearchCheckpointEvent(stage, _evaluationsUsed, seedKind);
        return reason;
    }

    private static (SearchCheckpointStage Stage, bool ConsumesEvaluation) MapSeedStage(SeedCheckpointStage stage)
    {
        switch (stage)
        {
            case SeedCheckpointStage.DemandExpansion:
                return (SearchCheckpointStage.SeedDemandExpansion, false);
            case SeedCheckpointStage.PlacementEvaluation:
                return (SearchCheckpointStage.SeedPlacementEvaluation, true);
            case SeedCheckpointStage.CandidateValidation:
                return (SearchCheckpointStage.SeedCandidateValidation, true);
            case SeedCheckpointStage.CandidateSelection:
                return (SearchCheckpointStage.SeedCandidateSelection, false);
            default:
                throw new ArgumentOutOfRangeException(nameof(stage), stage, "Seed checkpoint stage is undefined.");
        }
    }

    private static SeedCheckpointSignal MapStopToSeedSignal(SolverTerminationReason? stop)
    {
        if (!stop.HasValue)
        {
            return SeedCheckpointSignal.Continue;
        }

        switch (stop.Value)
        {
            case SolverTerminationReason.WorkBudgetExhausted:
                return SeedCheckpointSignal.WorkBudgetExhausted;
            case SolverTerminationReason.Cancelled:
                return SeedCheckpointSignal.Cancelled;
            case SolverTerminationReason.TimedOut:
                return SeedCheckpointSignal.TimedOut;
            default:
                throw new ArgumentOutOfRangeException(nameof(stop), stop.Value, "Unsupported seed stop reason.");
        }
    }
}
