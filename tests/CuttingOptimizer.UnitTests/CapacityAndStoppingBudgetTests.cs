using System.Diagnostics;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;
using Xunit.Abstractions;

namespace CuttingOptimizer.UnitTests;

public sealed class CapacityAndStoppingBudgetTests
{
    private const long MaxLengthInternalUnits = 16_000_000_000; // 10 km = 10,000,000 mm * 1,600
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    private readonly ITestOutputHelper _output;

    public CapacityAndStoppingBudgetTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Default_and_override_demand_and_server_limits_enforce_exact_boundaries()
    {
        // Defaults match approved starting ceilings.
        Assert.Equal(1_000, DemandLimits.Default.MaximumDemandRows);
        Assert.Equal(10_000, DemandLimits.Default.MaximumExpandedPieces);
        Assert.Equal(1_000_000, ServerLimits.Default.MaximumCandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(10), ServerLimits.Default.MaximumExecutionTime);

        var settings = CreateSettings(stockMm: 1000, bladeMm: 3, minRemnantMm: 10);

        // Default 1,000 rows / 10,000 expanded pieces: exact accept.
        var exactRows = BuildRows(rowCount: 1_000, quantityPerRow: 10, baseLengthInternalUnits: 160_000);
        var exactResult = CuttingProblemFactory.Create("Steel", "Bar", settings, exactRows, DemandLimits.Default);
        Assert.True(exactResult.IsSuccess);
        Assert.Equal(1_000, exactResult.Value!.Pieces.Count);

        // Default +1 row rejected.
        var tooManyRows = BuildRows(rowCount: 1_001, quantityPerRow: 1, baseLengthInternalUnits: 160_000);
        var rowLimitResult = CuttingProblemFactory.Create("Steel", "Bar", settings, tooManyRows, DemandLimits.Default);
        Assert.False(rowLimitResult.IsSuccess);
        Assert.NotEmpty(rowLimitResult.Errors);

        // Default +1 expanded piece rejected without expansion.
        var tooManyPieces = BuildRows(rowCount: 1_000, quantityPerRow: 10, baseLengthInternalUnits: 160_000).ToList();
        tooManyPieces[999] = new RequiredPiece(tooManyPieces[999].LineId, tooManyPieces[999].Length, 11);
        var pieceLimitResult = CuttingProblemFactory.Create("Steel", "Bar", settings, tooManyPieces, DemandLimits.Default);
        Assert.False(pieceLimitResult.IsSuccess);
        Assert.NotEmpty(pieceLimitResult.Errors);

        // Custom overridden ceilings (stricter and higher).
        var stricterDemand = new DemandLimits(maximumDemandRows: 3, maximumExpandedPieces: 5);
        var stricterServer = new ServerLimits(stricterDemand, maximumCandidateEvaluations: 50, maximumExecutionTime: TimeSpan.FromSeconds(2));

        Assert.True(CuttingProblemFactory.Create("Steel", "Bar", settings, BuildRows(3, 1, 160_000), stricterDemand).IsSuccess);
        Assert.False(CuttingProblemFactory.Create("Steel", "Bar", settings, BuildRows(4, 1, 160_000), stricterDemand).IsSuccess);
        Assert.True(EffectiveExecutionLimits.Create(new RequestedExecutionLimits(50, TimeSpan.FromSeconds(2)), stricterServer).IsSuccess);
        Assert.False(EffectiveExecutionLimits.Create(new RequestedExecutionLimits(51, TimeSpan.FromSeconds(2)), stricterServer).IsSuccess);
        Assert.False(EffectiveExecutionLimits.Create(new RequestedExecutionLimits(50, TimeSpan.FromMilliseconds(2001)), stricterServer).IsSuccess);

        var higherDemand = new DemandLimits(maximumDemandRows: 1_200, maximumExpandedPieces: 12_000);
        var higherServer = new ServerLimits(higherDemand, maximumCandidateEvaluations: 2_000_000, maximumExecutionTime: TimeSpan.FromSeconds(20));
        Assert.True(CuttingProblemFactory.Create("Steel", "Bar", settings, BuildRows(1_200, 10, 160_000), higherDemand).IsSuccess);
        Assert.True(EffectiveExecutionLimits.Create(new RequestedExecutionLimits(2_000_000, TimeSpan.FromSeconds(20)), higherServer).IsSuccess);
    }

    [Fact]
    public void Fixed_ten_km_length_boundary_accepts_max_and_rejects_max_plus_one_without_overflow()
    {
        Assert.Equal(MaxLengthInternalUnits, LengthOperations.MaxInternalUnits);

        var exactMax = LengthOperations.FromInternalUnits(MaxLengthInternalUnits, LengthUnit.Millimeter, allowZero: false);
        Assert.Equal(MaxLengthInternalUnits, exactMax.InternalValue);
        Assert.Equal("10000000", LengthOperations.Format(exactMax));
        Assert.Equal(exactMax, LengthOperations.Parse("10000000", LengthUnit.Millimeter, allowZero: false));
        Assert.Equal(exactMax, LengthOperations.Parse("10000", LengthUnit.Meter, allowZero: false));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            return LengthOperations.FromInternalUnits(MaxLengthInternalUnits + 1, LengthUnit.Millimeter, allowZero: false);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            return LengthOperations.Parse("10000000.000625", LengthUnit.Millimeter, allowZero: false);
        });

        // Partial kerf overhang at 10 km must not overflow or fail range checks.
        var maxSettings = new CuttingSettings(
            LengthUnit.Millimeter,
            exactMax,
            LengthOperations.Parse("3", LengthUnit.Millimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.FromInternalUnits(0, LengthUnit.Millimeter, allowZero: true),
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            objective: OptimizationObjective.BarsThenWaste);

        var nearMaxPiece = LengthOperations.FromInternalUnits(MaxLengthInternalUnits - 1_600, LengthUnit.Millimeter, allowZero: false);
        var placement = CuttingBar.EvaluateFreshBar(maxSettings, nearMaxPiece);
        Assert.True(placement.IsSuccess);
        Assert.True(placement.Value!.IsFeasible);
        Assert.Equal(1_600, placement.Value.AccountedKerf!.Value.InternalValue);
        Assert.Equal(MaxLengthInternalUnits, placement.Value.ResultingBar!.AccountedMaterialLength.InternalValue);
    }

    [Fact]
    public void Evaluation_counting_and_metadata_satisfy_TA_009_invariants()
    {
        var problem = CreateProblem(
            [
                new RequiredPiece("A", LengthOperations.FromInternalUnits(96_000, LengthUnit.Millimeter, false), 1),
                new RequiredPiece("B", LengthOperations.FromInternalUnits(80_000, LengthUnit.Millimeter, false), 1),
                new RequiredPiece("C", LengthOperations.FromInternalUnits(56_000, LengthUnit.Millimeter, false), 1),
                new RequiredPiece("D", LengthOperations.FromInternalUnits(24_000, LengthUnit.Millimeter, false), 1)
            ],
            stockMm: 100,
            bladeMm: 0,
            minRemnantMm: 10);

        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(500, TimeSpan.FromSeconds(10))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();
        var result = optimizer.Optimize(problem, limits);

        Assert.Equal("BoundedLocalSearch1D", result.AlgorithmName);
        Assert.Equal("1.0.0", result.AlgorithmVersion);
        Assert.False(result.OptimalityProven);
        Assert.True(result.EvaluationsUsed > 0);
        Assert.True(result.EvaluationsUsed <= result.WorkBudget);
        Assert.Equal(500, result.WorkBudget);
        Assert.True(result.HasSelectedPlan);
        Assert.Equal(result.AlgorithmName, result.SelectedPlan!.AlgorithmName);
        Assert.Equal(result.AlgorithmVersion, result.SelectedPlan.AlgorithmVersion);
        Assert.Equal(result.SolverTerminationReason, result.SelectedPlan.SolverTerminationReason);
        Assert.False(result.SelectedPlan.OptimalityProven);

        // Repeat with identical inputs and verify deterministic plan & evaluation count.
        var repeat = optimizer.Optimize(problem, limits);
        Assert.Equal(result.EvaluationsUsed, repeat.EvaluationsUsed);
        Assert.Equal(result.SolverTerminationReason, repeat.SolverTerminationReason);
        Assert.Equal(result.SelectedPlan.Totals.UsedBarCount, repeat.SelectedPlan!.Totals.UsedBarCount);
        Assert.Equal(result.SelectedPlan.Totals.TotalDiscardedInternalUnits, repeat.SelectedPlan.Totals.TotalDiscardedInternalUnits);

        AssertMaterialBalance(result.SelectedPlan);
        AssertAllDemandFulfilled(problem, result.SelectedPlan);
    }

    [Fact]
    public void Fake_time_provider_enforces_TA_009_precedence_and_latches_first_stop()
    {
        var problem = CreateProblem(
            [
                new RequiredPiece("P1", LengthOperations.FromInternalUnits(64_000, LengthUnit.Millimeter, false), 2),
                new RequiredPiece("P2", LengthOperations.FromInternalUnits(48_000, LengthUnit.Millimeter, false), 2)
            ],
            stockMm: 100,
            bladeMm: 3,
            minRemnantMm: 10);

        // Cancelled + TimedOut + WorkBudgetExhausted all ready at the exact same checkpoint => Cancelled wins.
        // Call 1 captures _startTimestamp at BaseUtc; Call 2+ reports BaseUtc + 5s.
        var alreadyExpiredClock = new StepAdvancingTimeProvider(BaseUtc, TimeSpan.FromSeconds(5), advanceAfterCall: 2);
        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        var exhaustedLimits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(1, TimeSpan.FromSeconds(1))).Value!;
        var cancelOptimizer = new BoundedLocalSearchOptimizer(timeProvider: alreadyExpiredClock);
        var cancelResult = cancelOptimizer.Optimize(problem, exhaustedLimits, cancelledCts.Token);
        Assert.Equal(SolverTerminationReason.Cancelled, cancelResult.SolverTerminationReason);
        Assert.Null(cancelResult.SelectedPlan);
        Assert.Equal(0, cancelResult.EvaluationsUsed);

        // TimedOut + WorkBudgetExhausted ready at the same checkpoint (no cancellation) => TimedOut wins.
        // Advance the fake clock right after the 1st evaluation completes (so EvaluationsUsed == WorkBudget == 1)
        // before the next checkpoint is evaluated.
        var expiredClock = new ManualTimeProvider(BaseUtc);
        var triggeringSeed = new EvalTriggeredSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAfterEvalCount: 1,
            () =>
            {
                expiredClock.Advance(TimeSpan.FromSeconds(5));
            });
        var timeoutOptimizer = new BoundedLocalSearchOptimizer(triggeringSeed, expiredClock);
        var timeoutResult = timeoutOptimizer.Optimize(problem, exhaustedLimits, CancellationToken.None);
        Assert.Equal(SolverTerminationReason.TimedOut, timeoutResult.SolverTerminationReason);
        Assert.Null(timeoutResult.SelectedPlan);
        Assert.Equal(1, timeoutResult.EvaluationsUsed);

        // WorkBudgetExhausted only before any seed completes => truthful no-plan exhaustion.
        var tinyBudgetLimits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(1, TimeSpan.FromSeconds(10))).Value!;
        var budgetOptimizer = new BoundedLocalSearchOptimizer(timeProvider: new StepAdvancingTimeProvider(BaseUtc, TimeSpan.Zero, int.MaxValue));
        var noPlanBudgetResult = budgetOptimizer.Optimize(problem, tinyBudgetLimits, CancellationToken.None);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, noPlanBudgetResult.SolverTerminationReason);
        Assert.Null(noPlanBudgetResult.SelectedPlan);
        Assert.Equal(1, noPlanBudgetResult.EvaluationsUsed);
        Assert.True(noPlanBudgetResult.EvaluationsUsed <= noPlanBudgetResult.WorkBudget);
    }

    [Fact]
    public void Timeout_and_work_budget_exhaustion_with_incumbent_preserve_truthful_status_and_validated_plan()
    {
        var pieces = new List<RequiredPiece>();
        for (var i = 0; i < 8; i++)
        {
            pieces.Add(new RequiredPiece($"L{i:D2}", LengthOperations.FromInternalUnits(32_000 + (i * 3_200), LengthUnit.Millimeter, false), 2));
        }

        var problem = CreateProblem(pieces, stockMm: 100, bladeMm: 3, minRemnantMm: 10);

        // Exhaust during local search after seeds finish => retained validated plan with WorkBudgetExhausted.
        var seedOnlyCheck = new BoundedLocalSearchOptimizer().Optimize(
            problem,
            EffectiveExecutionLimits.Create(new RequestedExecutionLimits(10_000, TimeSpan.FromSeconds(10))).Value!);
        Assert.True(seedOnlyCheck.HasSelectedPlan);

        var tightBudget = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(40, TimeSpan.FromSeconds(10))).Value!;
        var exhaustedWithPlan = new BoundedLocalSearchOptimizer().Optimize(problem, tightBudget);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, exhaustedWithPlan.SolverTerminationReason);
        Assert.True(exhaustedWithPlan.EvaluationsUsed <= exhaustedWithPlan.WorkBudget);
        Assert.False(exhaustedWithPlan.OptimalityProven);
        Assert.True(exhaustedWithPlan.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, exhaustedWithPlan.SelectedPlan!.SolverTerminationReason);
        AssertMaterialBalance(exhaustedWithPlan.SelectedPlan);
        AssertAllDemandFulfilled(problem, exhaustedWithPlan.SelectedPlan);

        // Trigger timeout after enough calls so a validated incumbent exists.
        var timeoutClock = new StepAdvancingTimeProvider(BaseUtc, TimeSpan.FromSeconds(10), advanceAfterCall: 60);
        var timedOutWithPlan = new BoundedLocalSearchOptimizer(timeProvider: timeoutClock).Optimize(
            problem,
            EffectiveExecutionLimits.Create(new RequestedExecutionLimits(10_000, TimeSpan.FromSeconds(5))).Value!);
        Assert.Equal(SolverTerminationReason.TimedOut, timedOutWithPlan.SolverTerminationReason);
        Assert.False(timedOutWithPlan.OptimalityProven);
        Assert.True(timedOutWithPlan.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.TimedOut, timedOutWithPlan.SelectedPlan!.SolverTerminationReason);
        AssertMaterialBalance(timedOutWithPlan.SelectedPlan);
        AssertAllDemandFulfilled(problem, timedOutWithPlan.SelectedPlan);
    }

    [Fact]
    public async Task Job_execution_policy_and_separate_five_second_finalization_budget_are_wired_via_time_provider()
    {
        Assert.Equal(3, JobExecutionPolicy.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), JobExecutionPolicy.FirstRetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.SecondRetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(1), JobExecutionPolicy.GetRetryDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.GetRetryDelay(2));
        Assert.Null(JobExecutionPolicy.GetRetryDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(30), JobExecutionPolicy.LeaseDuration);
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.LeaseRenewalInterval);
        Assert.Equal(TimeSpan.FromSeconds(1), JobExecutionPolicy.WorkerPollInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), JobExecutionPolicy.ValidationFinalizationBudget);
        Assert.Equal(25, JobRecoveryCoordinator.DefaultBatchSize);

        // Verify JobAttemptExecutor commits ValidationBudgetExhausted when validation exceeds 5s via injected TimeProvider.
        var clock = new ManualTimeProvider(BaseUtc);
        var problem = CreateProblem(
            [new RequiredPiece("A", LengthOperations.FromInternalUnits(80_000, LengthUnit.Millimeter, false), 1)],
            stockMm: 100,
            bladeMm: 3,
            minRemnantMm: 10);
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(500, TimeSpan.FromSeconds(5))).Value!;
        var lease = new JobExecutionLease(
            Guid.NewGuid(),
            Guid.NewGuid(),
            AttemptNumber: 1,
            FenceToken: 1,
            LeaseExpiresAtUtc: BaseUtc.UtcDateTime.AddSeconds(30),
            Problem: problem,
            EffectiveLimits: limits,
            IsUsageEligible: true);

        var plan = new BoundedLocalSearchOptimizer().Optimize(problem, limits).SelectedPlan!;
        var leasePort = new StubLeasePort(lease);
        var finalizationPort = new StubFinalizationPort(lease);
        var optimizer = new StubOptimizer(plan);

        var executor = new JobAttemptExecutor(
            leasePort,
            finalizationPort,
            optimizer,
            clock,
            (p, candidate) =>
            {
                // Advance the fake clock past the 5-second validation/finalization budget.
                clock.Advance(TimeSpan.FromSeconds(5) + TimeSpan.FromMilliseconds(1));
                return CuttingPlanValidator.Validate(p, candidate);
            });

        var cycle = await executor.ExecuteNextAsync();

        Assert.Equal(JobExecutionCycleOutcome.CompletedTerminalCommit, cycle.Outcome);
        Assert.NotNull(finalizationPort.LastFinalizeCommand);
        Assert.Equal(JobFailureReason.ValidationBudgetExhausted, finalizationPort.LastFinalizeCommand!.FailureReason);
        Assert.Null(finalizationPort.LastFinalizeCommand.ValidatedPlan);
        Assert.Equal(SolverTerminationReason.Completed, finalizationPort.LastFinalizeCommand.RawSolverTerminationReason);
    }

    [Fact]
    [Trait("Category", "Capacity")]
    public void Measure_default_full_cap_1000_rows_10000_pieces_and_1000000_eval_budget()
    {
        var settings = CreateSettings(stockMm: 6_000, bladeMm: 3, minRemnantMm: 150);
        var rows = BuildRows(rowCount: 1_000, quantityPerRow: 10, baseLengthInternalUnits: 400_000);

        var beforeAlloc = GC.GetTotalAllocatedBytes(precise: true);
        var gc0Before = GC.CollectionCount(0);
        var gc1Before = GC.CollectionCount(1);
        var gc2Before = GC.CollectionCount(2);

        var swCreate = Stopwatch.StartNew();
        var created = CuttingProblemFactory.Create("Steel", "Beam-1000x10", settings, rows, DemandLimits.Default);
        swCreate.Stop();

        Assert.True(created.IsSuccess);
        var problem = created.Value!;

        var limits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(
                ServerLimits.DefaultMaximumCandidateEvaluations,
                ServerLimits.DefaultMaximumExecutionTime),
            ServerLimits.Default).Value!;

        // Use real wall clock for measurement, honoring the approved 10-second cooperative ceiling.
        var optimizer = new BoundedLocalSearchOptimizer(timeProvider: TimeProvider.System);
        var swSolve = Stopwatch.StartNew();
        var result = optimizer.Optimize(problem, limits);
        swSolve.Stop();

        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeAlloc;
        var gc0 = GC.CollectionCount(0) - gc0Before;
        var gc1 = GC.CollectionCount(1) - gc1Before;
        var gc2 = GC.CollectionCount(2) - gc2Before;

        Assert.True(result.EvaluationsUsed <= result.WorkBudget);
        Assert.False(result.OptimalityProven);
        if (result.HasSelectedPlan)
        {
            AssertMaterialBalance(result.SelectedPlan!);
            AssertAllDemandFulfilled(problem, result.SelectedPlan!);
        }

        _output.WriteLine(
            $"CAPACITY_UNIT_FULL_CAP | rows=1000 | expandedPieces=10000 | workBudget={result.WorkBudget} | " +
            $"timeBudgetMs={(long)limits.ExecutionTime.TotalMilliseconds} | createMs={swCreate.ElapsedMilliseconds} | " +
            $"solveMs={swSolve.ElapsedMilliseconds} | evaluationsUsed={result.EvaluationsUsed} | " +
            $"termination={result.SolverTerminationReason} | hasPlan={result.HasSelectedPlan} | " +
            $"usedBars={(result.SelectedPlan?.Totals.UsedBarCount ?? -1)} | " +
            $"discardedUnits={(result.SelectedPlan?.Totals.TotalDiscardedInternalUnits ?? -1)} | " +
            $"reusableUnits={(result.SelectedPlan?.Totals.TotalReusableRemnantInternalUnits ?? -1)} | " +
            $"allocatedBytes={allocatedBytes} | gc0={gc0} | gc1={gc1} | gc2={gc2}");
    }

    [Fact]
    [Trait("Category", "Capacity")]
    public void Measure_deterministic_1000000_evaluation_exhaustion_unit_workload()
    {
        // Moderate piece count with WasteThenBars objective exercises local search up to a high evaluation count.
        var pieces = new List<RequiredPiece>();
        for (var i = 0; i < 40; i++)
        {
            pieces.Add(new RequiredPiece(
                $"E{i:D3}",
                LengthOperations.FromInternalUnits(200_000 + ((i % 13) * 24_000), LengthUnit.Millimeter, false),
                3));
        }

        var problem = CreateProblem(pieces, stockMm: 1_200, bladeMm: 3, minRemnantMm: 100, objective: OptimizationObjective.WasteThenBars);
        var limits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(
                ServerLimits.DefaultMaximumCandidateEvaluations,
                TimeSpan.FromSeconds(10)),
            ServerLimits.Default).Value!;

        var beforeAlloc = GC.GetTotalAllocatedBytes(precise: true);
        var gc0Before = GC.CollectionCount(0);
        var gc1Before = GC.CollectionCount(1);
        var gc2Before = GC.CollectionCount(2);

        var sw = Stopwatch.StartNew();
        var result = new BoundedLocalSearchOptimizer(timeProvider: new ManualTimeProvider(BaseUtc)).Optimize(problem, limits);
        sw.Stop();

        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - beforeAlloc;
        var gc0 = GC.CollectionCount(0) - gc0Before;
        var gc1 = GC.CollectionCount(1) - gc1Before;
        var gc2 = GC.CollectionCount(2) - gc2Before;

        Assert.Equal(ServerLimits.DefaultMaximumCandidateEvaluations, result.EvaluationsUsed);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, result.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.True(result.HasSelectedPlan);
        AssertMaterialBalance(result.SelectedPlan!);
        AssertAllDemandFulfilled(problem, result.SelectedPlan!);

        _output.WriteLine(
            $"CAPACITY_UNIT_EVAL_SEARCH | rows=40 | expandedPieces=120 | workBudget={result.WorkBudget} | " +
            $"solveMs={sw.ElapsedMilliseconds} | evaluationsUsed={result.EvaluationsUsed} | " +
            $"termination={result.SolverTerminationReason} | usedBars={result.SelectedPlan!.Totals.UsedBarCount} | " +
            $"discardedUnits={result.SelectedPlan.Totals.TotalDiscardedInternalUnits} | " +
            $"allocatedBytes={allocatedBytes} | gc0={gc0} | gc1={gc1} | gc2={gc2}");
    }

    private static CuttingSettings CreateSettings(
        int stockMm,
        int bladeMm,
        int minRemnantMm,
        OptimizationObjective objective = OptimizationObjective.BarsThenWaste)
    {
        return new CuttingSettings(
            LengthUnit.Millimeter,
            LengthOperations.FromInternalUnits(stockMm * 1_600L, LengthUnit.Millimeter, allowZero: false),
            LengthOperations.FromInternalUnits(bladeMm * 1_600L, LengthUnit.Millimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.FromInternalUnits(minRemnantMm * 1_600L, LengthUnit.Millimeter, allowZero: true),
            boundaryPolicy: ActualCutBoundaryPolicy.RequireFullKerf,
            objective: objective);
    }

    private static CuttingProblem CreateProblem(
        IReadOnlyList<RequiredPiece> pieces,
        int stockMm,
        int bladeMm,
        int minRemnantMm,
        OptimizationObjective objective = OptimizationObjective.BarsThenWaste)
    {
        var settings = CreateSettings(stockMm, bladeMm, minRemnantMm, objective);
        var result = CuttingProblemFactory.Create("Steel", "Profile-Cap", settings, pieces);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }

    private static RequiredPiece[] BuildRows(int rowCount, int quantityPerRow, long baseLengthInternalUnits)
    {
        var rows = new RequiredPiece[rowCount];
        for (var i = 0; i < rowCount; i++)
        {
            var len = baseLengthInternalUnits + ((i % 20) * 16_000L);
            rows[i] = new RequiredPiece(
                $"R{i:D4}",
                LengthOperations.FromInternalUnits(len, LengthUnit.Millimeter, allowZero: false),
                quantityPerRow);
        }

        return rows;
    }

    private static void AssertMaterialBalance(CuttingPlan plan)
    {
        for (var i = 0; i < plan.Bars.Count; i++)
        {
            var bar = plan.Bars[i].Accounting;
            var accounted = bar.StartTrim.InternalValue
                + bar.EndTrim.InternalValue
                + bar.PiecesLength.InternalValue
                + bar.AccountedKerf.InternalValue
                + bar.RemainingLength.InternalValue;
            Assert.Equal(bar.StockLength.InternalValue, accounted);
        }
    }

    private static void AssertAllDemandFulfilled(CuttingProblem problem, CuttingPlan plan)
    {
        var expected = new HashSet<(string LineId, long InstanceIndex, long LengthInternalUnits)>();
        foreach (var row in problem.Pieces)
        {
            for (long i = 0; i < row.Quantity; i++)
            {
                Assert.True(expected.Add((row.LineId!, i, row.Length.InternalValue)));
            }
        }

        var actual = new HashSet<(string LineId, long InstanceIndex, long LengthInternalUnits)>();
        foreach (var bar in plan.Bars)
        {
            foreach (var placement in bar.Placements)
            {
                Assert.True(actual.Add((placement.LineId, placement.InstanceIndex, placement.Length.InternalValue)));
            }
        }

        Assert.Equal(expected, actual);
    }

    private sealed class StepAdvancingTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _initialUtc;
        private readonly TimeSpan _advanceAmount;
        private readonly int _advanceAfterCall;
        private int _calls;

        public StepAdvancingTimeProvider(DateTimeOffset initialUtc, TimeSpan advanceAmount, int advanceAfterCall)
        {
            _initialUtc = initialUtc;
            _advanceAmount = advanceAmount;
            _advanceAfterCall = advanceAfterCall;
        }

        public override long TimestampFrequency
        {
            get
            {
                return TimeSpan.TicksPerSecond;
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _initialUtc;
        }

        public override long GetTimestamp()
        {
            _calls++;
            if (_calls >= _advanceAfterCall)
            {
                return _initialUtc.UtcTicks + _advanceAmount.Ticks;
            }

            return _initialUtc.UtcTicks;
        }
    }

    private sealed class EvalTriggeredSeedOptimizer : ICuttingSeedOptimizer
    {
        private readonly ICuttingSeedOptimizer _inner;
        private readonly int _triggerAfterEvalCount;
        private readonly Action _onTrigger;

        public EvalTriggeredSeedOptimizer(ICuttingSeedOptimizer inner, int triggerAfterEvalCount, Action onTrigger)
        {
            _inner = inner;
            _triggerAfterEvalCount = triggerAfterEvalCount;
            _onTrigger = onTrigger;
        }

        public CuttingSeedOptimizationResult GenerateSeeds(
            CuttingProblem problem,
            ISeedSearchCheckpoint? checkpoint = null)
        {
            var spy = new SpyCheckpoint(checkpoint ?? NoOpSeedSearchCheckpoint.Instance, _triggerAfterEvalCount, _onTrigger);
            return _inner.GenerateSeeds(problem, spy);
        }

        private sealed class SpyCheckpoint : ISeedSearchCheckpoint
        {
            private readonly ISeedSearchCheckpoint _inner;
            private readonly int _triggerAfterEvalCount;
            private readonly Action _onTrigger;
            private int _evalCalls;

            public SpyCheckpoint(ISeedSearchCheckpoint inner, int triggerAfterEvalCount, Action onTrigger)
            {
                _inner = inner;
                _triggerAfterEvalCount = triggerAfterEvalCount;
                _onTrigger = onTrigger;
            }

            public SeedCheckpointSignal Check(SeedCheckpointEvent checkpoint)
            {
                var signal = _inner.Check(checkpoint);
                if (checkpoint.Stage is SeedCheckpointStage.PlacementEvaluation or SeedCheckpointStage.CandidateValidation)
                {
                    _evalCalls++;
                    if (_evalCalls == _triggerAfterEvalCount)
                    {
                        _onTrigger();
                    }
                }

                return signal;
            }
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public ManualTimeProvider(DateTimeOffset initialUtc)
        {
            _now = initialUtc;
        }

        public override long TimestampFrequency
        {
            get
            {
                return TimeSpan.TicksPerSecond;
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }

        public override long GetTimestamp()
        {
            return _now.UtcTicks;
        }

        public void Advance(TimeSpan delta)
        {
            _now = _now.Add(delta);
        }
    }

    private sealed class StubLeasePort : IJobExecutionLeasePort
    {
        private readonly JobExecutionLease _lease;
        private bool _claimed;

        public StubLeasePort(JobExecutionLease lease)
        {
            _lease = lease;
        }

        public Task<ClaimAttemptResult> TryClaimNextAsync(ClaimAttemptCommand command, CancellationToken cancellationToken = default)
        {
            if (_claimed)
            {
                return Task.FromResult(new ClaimAttemptResult(null));
            }

            _claimed = true;
            return Task.FromResult(new ClaimAttemptResult(_lease));
        }

        public Task<CommitStartResult> CommitComputationStartAsync(CommitStartCommand command, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new CommitStartResult(CommitStartOutcome.Started, command.UtcNow, null));
        }

        public Task<LeaseRenewalResult> RenewLeaseAsync(RenewLeaseCommand command, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new LeaseRenewalResult(
                LeaseRenewalOutcome.Renewed,
                command.UtcNow.Add(JobExecutionPolicy.LeaseDuration),
                null));
        }
    }

    private sealed class StubFinalizationPort : IJobFinalizationPort
    {
        private readonly JobExecutionLease _lease;

        public StubFinalizationPort(JobExecutionLease lease)
        {
            _lease = lease;
        }

        public FinalizeJobCommand? LastFinalizeCommand { get; private set; }

        public Task<InterruptionRecordResult> RecordTimeoutAsync(RecordTimeoutCommand command, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Timeout recording is not expected in this test.");
        }

        public Task<InfrastructureInterruptionResult> RecordInfrastructureInterruptionAsync(
            InfrastructureInterruptionCommand command,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Infrastructure interruption is not expected in this test.");
        }

        public Task<FinalizationResult> FinalizeTerminalOutcomeAsync(
            FinalizeJobCommand command,
            CancellationToken cancellationToken = default)
        {
            LastFinalizeCommand = command;
            var snapshot = new JobStatusSnapshot(
                _lease.JobId,
                "internal-owner",
                JobStatus.Failed,
                PendingInterruption: null,
                CommittedTerminationReason: JobTerminationReason.Failed,
                RawSolverTerminationReason: command.RawSolverTerminationReason,
                FailureReason: command.FailureReason,
                IsUsageEligible: true,
                AttemptCount: _lease.AttemptNumber,
                HasRetainedPlan: false,
                CreatedAtUtc: BaseUtc.UtcDateTime,
                UpdatedAtUtc: command.UtcNow,
                CompletedAtUtc: command.UtcNow);
            return Task.FromResult(new FinalizationResult(FinalizationOutcome.Finalized, snapshot));
        }
    }

    private sealed class StubOptimizer : ICuttingOptimizer
    {
        private readonly CuttingPlan _plan;

        public StubOptimizer(CuttingPlan plan)
        {
            _plan = plan;
        }

        public string AlgorithmName
        {
            get
            {
                return _plan.AlgorithmName;
            }
        }

        public string AlgorithmVersion
        {
            get
            {
                return _plan.AlgorithmVersion;
            }
        }

        public CuttingOptimizationResult Optimize(
            CuttingProblem problem,
            EffectiveExecutionLimits effectiveLimits,
            CancellationToken cancellationToken = default)
        {
            return new CuttingOptimizationResult(
                _plan,
                SolverTerminationReason.Completed,
                AlgorithmName,
                AlgorithmVersion,
                evaluationsUsed: 1,
                workBudget: effectiveLimits.CandidateEvaluations,
                lastCheckpoint: new SearchCheckpointEvent(SearchCheckpointStage.CandidateValidation, 1),
                seeds: [],
                errors: []);
        }
    }
}
