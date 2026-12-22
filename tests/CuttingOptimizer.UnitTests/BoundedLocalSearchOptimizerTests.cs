using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using static CuttingOptimizer.UnitTests.SettingsTests;

namespace CuttingOptimizer.UnitTests;

public class BoundedLocalSearchOptimizerTests
{
    [Fact]
    public void Bars_then_waste_relocation_strictly_improves_winning_bfd_seed()
    {
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(50), 1),
                new("c", Units(35), 1),
                new("d", Units(15), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.BarsThenWaste);
        var limits = EffectiveExecutionLimits.Create().Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, result.SelectedPlan!.SolverTerminationReason);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmName, result.AlgorithmName);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmVersion, result.AlgorithmVersion);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmName, result.SelectedPlan.AlgorithmName);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmVersion, result.SelectedPlan.AlgorithmVersion);
        Assert.False(result.OptimalityProven);
        Assert.False(result.SelectedPlan.OptimalityProven);
        Assert.Equal(ServerLimits.DefaultMaximumCandidateEvaluations, result.WorkBudget);
        Assert.Empty(result.Errors);

        var onePieceSeed = result.Seeds[0].Plan;
        var bfdSeed = result.Seeds[1].Plan;
        Assert.Equal(4, onePieceSeed.Totals.UsedBarCount);
        Assert.Equal(2, bfdSeed.Totals.UsedBarCount);
        Assert.Equal(5, bfdSeed.Totals.TotalDiscardedInternalUnits);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan, onePieceSeed) < 0);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan, bfdSeed) < 0);

        Assert.Equal(2, result.SelectedPlan.Totals.UsedBarCount);
        Assert.Equal(0, result.SelectedPlan.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(40, result.SelectedPlan.Totals.TotalReusableRemnantInternalUnits);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Waste_then_bars_relocation_strictly_improves_winning_one_piece_seed()
    {
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(35), 1),
                new("c", Units(35), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.WasteThenBars);
        var limits = EffectiveExecutionLimits.Create().Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, result.SelectedPlan!.SolverTerminationReason);
        Assert.False(result.OptimalityProven);

        var onePieceSeed = result.Seeds[0].Plan;
        var bfdSeed = result.Seeds[1].Plan;
        Assert.Equal(0, onePieceSeed.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(3, onePieceSeed.Totals.UsedBarCount);
        Assert.Equal(5, bfdSeed.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(2, bfdSeed.Totals.UsedBarCount);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan, onePieceSeed) < 0);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan, bfdSeed) < 0);

        Assert.Equal(0, result.SelectedPlan.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(2, result.SelectedPlan.Totals.UsedBarCount);
        Assert.Equal(70, result.SelectedPlan.Totals.TotalReusableRemnantInternalUnits);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Waste_then_bars_relocate_to_new_bar_strictly_improves_winning_bfd_seed()
    {
        var problem = Problem(
            [
                new("a", Units(85), 1),
                new("b", Units(40), 1),
                new("c", Units(30), 1),
                new("d", Units(20), 1),
                new("e", Units(15), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(20),
            objective: OptimizationObjective.WasteThenBars);
        var limits = EffectiveExecutionLimits.Create().Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);

        var onePieceSeed = result.Seeds[0].Plan;
        var bfdSeed = result.Seeds[1].Plan;
        Assert.Equal(15, onePieceSeed.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(5, onePieceSeed.Totals.UsedBarCount);
        Assert.Equal(10, bfdSeed.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(2, bfdSeed.Totals.UsedBarCount);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan!, bfdSeed) < 0);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan!, onePieceSeed) < 0);

        Assert.Equal(0, result.SelectedPlan!.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(3, result.SelectedPlan.Totals.UsedBarCount);
        Assert.Equal(110, result.SelectedPlan.Totals.TotalReusableRemnantInternalUnits);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Waste_then_bars_split_strictly_improves_winning_bfd_seed_when_relocations_cannot()
    {
        var problem = Problem(
            [
                new("a", Units(65), 1),
                new("b", Units(35), 1),
                new("c", Units(25), 3),
                new("d", Units(20), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(40),
            objective: OptimizationObjective.WasteThenBars);
        var limits = EffectiveExecutionLimits.Create().Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);

        var onePieceSeed = result.Seeds[0].Plan;
        var bfdSeed = result.Seeds[1].Plan;
        Assert.Equal(35, onePieceSeed.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(6, onePieceSeed.Totals.UsedBarCount);
        Assert.Equal(5, bfdSeed.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(2, bfdSeed.Totals.UsedBarCount);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan!, bfdSeed) < 0);
        Assert.True(CuttingPlanScoring.Compare(result.SelectedPlan!, onePieceSeed) < 0);

        Assert.Equal(0, result.SelectedPlan!.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(3, result.SelectedPlan.Totals.UsedBarCount);
        Assert.Equal(105, result.SelectedPlan.Totals.TotalReusableRemnantInternalUnits);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Bars_then_waste_skips_new_bar_and_split_phases_when_they_cannot_improve_bar_count()
    {
        var problem = Problem(
            [
                new("a", Units(65), 1),
                new("b", Units(35), 1),
                new("c", Units(25), 3),
                new("d", Units(20), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(40),
            objective: OptimizationObjective.BarsThenWaste);
        var limits = EffectiveExecutionLimits.Create().Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        Assert.Equal(2, result.SelectedPlan!.Totals.UsedBarCount);
        Assert.Equal(5, result.SelectedPlan.Totals.TotalDiscardedInternalUnits);
        Assert.NotEqual(SearchCheckpointStage.SplitEvaluation, result.LastCheckpoint!.Value.Stage);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Equal_score_candidates_never_replace_incumbent_and_repeated_permuted_runs_are_identical()
    {
        RequiredPiece[] orderOne =
        [
            new("a", Units(60), 1),
            new("b", Units(50), 1),
            new("c", Units(35), 1),
            new("d", Units(15), 1)
        ];
        RequiredPiece[] orderTwo =
        [
            new("d", Units(15), 1),
            new("b", Units(50), 1),
            new("a", Units(60), 1),
            new("c", Units(35), 1)
        ];
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(500, TimeSpan.FromSeconds(5))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var first = optimizer.Optimize(Problem(orderOne, stock: Units(100), minimum: Units(10)), limits);
        var repeated = optimizer.Optimize(Problem(orderOne, stock: Units(100), minimum: Units(10)), limits);
        var permuted = optimizer.Optimize(Problem(orderTwo, stock: Units(100), minimum: Units(10)), limits);

        Assert.Equal(SolverTerminationReason.Completed, first.SolverTerminationReason);
        Assert.Equal(first.EvaluationsUsed, repeated.EvaluationsUsed);
        Assert.Equal(first.EvaluationsUsed, permuted.EvaluationsUsed);
        Assert.Equal(first.LastCheckpoint, repeated.LastCheckpoint);
        Assert.Equal(first.LastCheckpoint, permuted.LastCheckpoint);
        AssertPlansIdentical(first.SelectedPlan!, repeated.SelectedPlan!);
        AssertPlansIdentical(first.SelectedPlan!, permuted.SelectedPlan!);
    }

    [Fact]
    public void Completed_seed_only_problem_counts_exact_placement_and_validation_evaluations()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(10, TimeSpan.FromSeconds(5))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        // Seed 1 (OnePiecePerBar): 2 placements + 1 validation = 3
        // Seed 2 (BestFitDecreasing): 1 fresh bar (60) + 1 open bar check (35) + 1 validation = 3
        // DemandExpansion (2) and CandidateSelection (1) do not consume evaluation budget.
        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        Assert.Equal(6, result.EvaluationsUsed);
        Assert.Equal(10, result.WorkBudget);
        Assert.Equal(new SearchCheckpointEvent(SearchCheckpointStage.PassStart, 6, null), result.LastCheckpoint);
        Assert.False(result.OptimalityProven);
    }

    [Theory]
    [InlineData(1, SearchCheckpointStage.SeedPlacementEvaluation, SeedCandidateKind.OnePiecePerBar)]
    [InlineData(2, SearchCheckpointStage.SeedCandidateValidation, SeedCandidateKind.OnePiecePerBar)]
    public void Work_budget_exhausted_before_first_incumbent_fails_without_plan(
        long budget,
        SearchCheckpointStage expectedStopStage,
        SeedCandidateKind expectedSeedKind)
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(budget, TimeSpan.FromSeconds(5))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.False(result.HasSelectedPlan);
        Assert.Null(result.SelectedPlan);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, result.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.Equal(budget, result.EvaluationsUsed);
        Assert.Equal(budget, result.WorkBudget);
        Assert.Equal(new SearchCheckpointEvent(expectedStopStage, budget, expectedSeedKind), result.LastCheckpoint);
        Assert.Empty(result.Seeds);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Work_budget_exhausted_after_first_seed_retains_validated_seed_incumbent()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(3, TimeSpan.FromSeconds(5))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, result.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, result.SelectedPlan!.SolverTerminationReason);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmName, result.SelectedPlan.AlgorithmName);
        Assert.Equal(BoundedLocalSearchOptimizer.DefaultAlgorithmVersion, result.SelectedPlan.AlgorithmVersion);
        Assert.False(result.OptimalityProven);
        Assert.False(result.SelectedPlan.OptimalityProven);
        Assert.Equal(3, result.EvaluationsUsed);
        Assert.Equal(3, result.WorkBudget);
        Assert.Equal(
            new SearchCheckpointEvent(SearchCheckpointStage.SeedPlacementEvaluation, 3, SeedCandidateKind.BestFitDecreasing),
            result.LastCheckpoint);
        Assert.Equal(2, result.SelectedPlan.Totals.UsedBarCount);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Work_budget_exhausted_at_seed_selection_reports_exhausted_and_retains_first_validated_seed()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(6, TimeSpan.FromSeconds(5))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, result.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, result.SelectedPlan!.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.Equal(6, result.EvaluationsUsed);
        Assert.Equal(new SearchCheckpointEvent(SearchCheckpointStage.SeedCandidateSelection, 6, null), result.LastCheckpoint);
        // DeterministicSeedOptimizer returns the first validated seed when interrupted before CandidateSelection.
        Assert.Equal(2, result.SelectedPlan.Totals.UsedBarCount);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);

        var completingLimits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(7, TimeSpan.FromSeconds(5))).Value!;
        var completed = optimizer.Optimize(problem, completingLimits);
        Assert.Equal(SolverTerminationReason.Completed, completed.SolverTerminationReason);
        Assert.Equal(6, completed.EvaluationsUsed);
        Assert.Equal(1, completed.SelectedPlan!.Totals.UsedBarCount);
    }

    [Fact]
    public void Work_budget_exhausted_during_local_search_retains_best_validated_incumbent()
    {
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(50), 1),
                new("c", Units(35), 1),
                new("d", Units(15), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.BarsThenWaste);
        var fullLimits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(500, TimeSpan.FromSeconds(5))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer();
        var fullResult = optimizer.Optimize(problem, fullLimits);
        Assert.Equal(SolverTerminationReason.Completed, fullResult.SolverTerminationReason);
        Assert.True(fullResult.EvaluationsUsed > 15);

        // 4 one-piece + 1 val + 7 BFD evals + 1 val = 13 seed evaluations;
        // 14 stops at MoveStart after src replay, 15 stops at RelocateEvaluation inside dst replay.
        var moveStartBudget = 14L;
        var moveStartLimits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(moveStartBudget, TimeSpan.FromSeconds(5))).Value!;
        var moveStartResult = optimizer.Optimize(problem, moveStartLimits);

        Assert.True(moveStartResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, moveStartResult.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, moveStartResult.SelectedPlan!.SolverTerminationReason);
        Assert.False(moveStartResult.OptimalityProven);
        Assert.Equal(moveStartBudget, moveStartResult.EvaluationsUsed);
        Assert.Equal(moveStartBudget, moveStartResult.WorkBudget);
        Assert.Equal(SearchCheckpointStage.MoveStart, moveStartResult.LastCheckpoint!.Value.Stage);
        AssertAllExpandedInstancesPresentOnce(problem, moveStartResult.SelectedPlan);
        AssertMaterialBalance(moveStartResult.SelectedPlan);

        var relocateBudget = 15L;
        var relocateLimits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(relocateBudget, TimeSpan.FromSeconds(5))).Value!;
        var relocateResult = optimizer.Optimize(problem, relocateLimits);

        Assert.True(relocateResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, relocateResult.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, relocateResult.SelectedPlan!.SolverTerminationReason);
        Assert.False(relocateResult.OptimalityProven);
        Assert.Equal(relocateBudget, relocateResult.EvaluationsUsed);
        Assert.Equal(relocateBudget, relocateResult.WorkBudget);
        Assert.Equal(SearchCheckpointStage.RelocateEvaluation, relocateResult.LastCheckpoint!.Value.Stage);
        AssertAllExpandedInstancesPresentOnce(problem, relocateResult.SelectedPlan);
        AssertMaterialBalance(relocateResult.SelectedPlan);
    }

    [Fact]
    public void Controlled_clock_timeout_stops_pre_incumbent_with_no_plan()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var fakeTime = new FakeTimeProvider();
        var seedSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 2,
            onTrigger: () => { fakeTime.Advance(TimeSpan.FromSeconds(2)); });
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(100, TimeSpan.FromSeconds(2))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer(seedSpy, fakeTime);

        var result = optimizer.Optimize(problem, limits);

        Assert.False(result.HasSelectedPlan);
        Assert.Null(result.SelectedPlan);
        Assert.Equal(SolverTerminationReason.TimedOut, result.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.Equal(0, result.EvaluationsUsed);
        Assert.Equal(2, seedSpy.ObservedCheckpoints);
        Assert.Equal(new SearchCheckpointEvent(SearchCheckpointStage.SeedDemandExpansion, 0, null), result.LastCheckpoint);
    }

    [Fact]
    public void Controlled_clock_timeout_after_first_seed_retains_validated_incumbent()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var fakeTime = new FakeTimeProvider();
        var seedSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 6,
            onTrigger: () => { fakeTime.Advance(TimeSpan.FromMilliseconds(500)); });
        var limits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(100, TimeSpan.FromMilliseconds(500))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer(seedSpy, fakeTime);

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.TimedOut, result.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.TimedOut, result.SelectedPlan!.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.Equal(3, result.EvaluationsUsed);
        Assert.Equal(6, seedSpy.ObservedCheckpoints);
        Assert.Equal(
            new SearchCheckpointEvent(SearchCheckpointStage.SeedPlacementEvaluation, 3, SeedCandidateKind.BestFitDecreasing),
            result.LastCheckpoint);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
    }

    [Fact]
    public void Controlled_clock_timeout_during_local_search_retains_incumbent_and_stops_new_work()
    {
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(50), 1),
                new("c", Units(35), 1),
                new("d", Units(15), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.BarsThenWaste);
        var autoAdvancing = new AdvancingTimeProvider(TimeSpan.FromMilliseconds(100), advanceAfterCall: 22);
        var limits = EffectiveExecutionLimits.Create(
            new RequestedExecutionLimits(500, TimeSpan.FromMilliseconds(100))).Value!;
        var optimizer = new BoundedLocalSearchOptimizer(new DeterministicSeedOptimizer(), autoAdvancing);

        var result = optimizer.Optimize(problem, limits);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.TimedOut, result.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.TimedOut, result.SelectedPlan!.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.True(result.EvaluationsUsed > 12);
        Assert.True(result.EvaluationsUsed < 500);
        Assert.True(
            result.LastCheckpoint!.Value.Stage is SearchCheckpointStage.PassStart
                or SearchCheckpointStage.MoveStart
                or SearchCheckpointStage.RelocateEvaluation
                or SearchCheckpointStage.CandidateValidation);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
        AssertMaterialBalance(result.SelectedPlan);
    }

    [Fact]
    public void Cancellation_stops_during_seed_expansion_after_first_seed_and_during_local_search()
    {
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(50), 1),
                new("c", Units(35), 1),
                new("d", Units(15), 1)
            ],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.BarsThenWaste);
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(500, TimeSpan.FromSeconds(5))).Value!;

        using var preCts = new CancellationTokenSource();
        var preSeedSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 2,
            onTrigger: () => { preCts.Cancel(); });
        var preResult = new BoundedLocalSearchOptimizer(preSeedSpy).Optimize(problem, limits, preCts.Token);

        Assert.False(preResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Cancelled, preResult.SolverTerminationReason);
        Assert.Equal(0, preResult.EvaluationsUsed);
        Assert.Equal(2, preSeedSpy.ObservedCheckpoints);

        using var seedPostCts = new CancellationTokenSource();
        var postSeedSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 10,
            onTrigger: () => { seedPostCts.Cancel(); });
        var postSeedResult = new BoundedLocalSearchOptimizer(postSeedSpy).Optimize(problem, limits, seedPostCts.Token);

        Assert.True(postSeedResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Cancelled, postSeedResult.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Cancelled, postSeedResult.SelectedPlan!.SolverTerminationReason);
        Assert.False(postSeedResult.OptimalityProven);
        Assert.Equal(10, postSeedSpy.ObservedCheckpoints);
        AssertAllExpandedInstancesPresentOnce(problem, postSeedResult.SelectedPlan);

        using var localCts = new CancellationTokenSource();
        var localTriggerTime = new CallbackTimeProvider(triggerAtCall: 22, onTrigger: () => { localCts.Cancel(); });
        var localResult = new BoundedLocalSearchOptimizer(timeProvider: localTriggerTime)
            .Optimize(problem, limits, localCts.Token);

        Assert.True(localResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Cancelled, localResult.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Cancelled, localResult.SelectedPlan!.SolverTerminationReason);
        Assert.False(localResult.OptimalityProven);
        Assert.True(localResult.EvaluationsUsed > 12);
        Assert.True(
            localResult.LastCheckpoint!.Value.Stage is SearchCheckpointStage.PassStart
                or SearchCheckpointStage.MoveStart
                or SearchCheckpointStage.RelocateEvaluation
                or SearchCheckpointStage.CandidateValidation);
        AssertAllExpandedInstancesPresentOnce(problem, localResult.SelectedPlan);
    }

    [Fact]
    public void Stop_precedence_prefers_cancelled_over_timed_out_over_work_budget_exhausted()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(1, TimeSpan.FromSeconds(5))).Value!;

        // At seed checkpoint 4 (OnePiecePerBar piece 2), evaluationsUsed == 1 == budget.
        // Constructor is GetTimestamp() call 1; checkpoints 1..4 are calls 2..5.
        using var cts = new CancellationTokenSource();
        var cancelAndTimeoutTime = new AdvancingTimeProvider(TimeSpan.FromSeconds(10), advanceAfterCall: 5);
        var cancelSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 4,
            onTrigger: () => { cts.Cancel(); });
        var cancelResult = new BoundedLocalSearchOptimizer(cancelSpy, cancelAndTimeoutTime).Optimize(problem, limits, cts.Token);
        Assert.Equal(SolverTerminationReason.Cancelled, cancelResult.SolverTerminationReason);
        Assert.Equal(1, cancelResult.EvaluationsUsed);

        var timeoutTime = new AdvancingTimeProvider(TimeSpan.FromSeconds(10), advanceAfterCall: 5);
        var timeoutResult = new BoundedLocalSearchOptimizer(new DeterministicSeedOptimizer(), timeoutTime).Optimize(problem, limits);
        Assert.Equal(SolverTerminationReason.TimedOut, timeoutResult.SolverTerminationReason);
        Assert.Equal(1, timeoutResult.EvaluationsUsed);

        var budgetResult = new BoundedLocalSearchOptimizer(new DeterministicSeedOptimizer(), new FakeTimeProvider()).Optimize(problem, limits);
        Assert.Equal(SolverTerminationReason.WorkBudgetExhausted, budgetResult.SolverTerminationReason);
        Assert.Equal(1, budgetResult.EvaluationsUsed);
    }

    [Fact]
    public void Job_lifecycle_maps_pre_and_post_incumbent_outcomes_without_algorithm_conflict()
    {
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var optimizer = new BoundedLocalSearchOptimizer();
        var utcNow = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

        var preLimits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(2, TimeSpan.FromSeconds(5))).Value!;
        var preResult = optimizer.Optimize(problem, preLimits);
        var preFinal = FinalizeJob(problem, preLimits, preResult, utcNow);
        Assert.Equal(JobStatus.Failed, preFinal.Status);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, preFinal.CommittedTerminationReason);
        Assert.Equal(JobFailureReason.WorkBudgetExhaustedWithoutPlan, preFinal.FailureReason);
        Assert.Null(preFinal.RetainedPlan);

        var postLimits = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(3, TimeSpan.FromSeconds(5))).Value!;
        var postResult = optimizer.Optimize(problem, postLimits);
        var postFinal = FinalizeJob(problem, postLimits, postResult, utcNow);
        Assert.Equal(JobStatus.Succeeded, postFinal.Status);
        Assert.Equal(JobTerminationReason.WorkBudgetExhausted, postFinal.CommittedTerminationReason);
        Assert.Null(postFinal.FailureReason);
        Assert.NotNull(postFinal.RetainedPlan);

        using var cts = new CancellationTokenSource();
        var seedSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 6,
            onTrigger: () => { cts.Cancel(); });
        var cancelResult = new BoundedLocalSearchOptimizer(seedSpy).Optimize(problem, postLimits, cts.Token);
        var cancelFinal = FinalizeJob(problem, postLimits, cancelResult, utcNow);
        Assert.Equal(JobStatus.Cancelled, cancelFinal.Status);
        Assert.Equal(JobTerminationReason.Cancelled, cancelFinal.CommittedTerminationReason);
        Assert.NotNull(cancelFinal.RetainedPlan);

        var fakeTime = new FakeTimeProvider();
        var timeoutSpy = new TriggeringSeedOptimizer(
            new DeterministicSeedOptimizer(),
            triggerAtCall: 6,
            onTrigger: () => { fakeTime.Advance(TimeSpan.FromSeconds(5)); });
        var timeoutResult = new BoundedLocalSearchOptimizer(timeoutSpy, fakeTime).Optimize(problem, postLimits);
        var timeoutFinal = FinalizeJob(problem, postLimits, timeoutResult, utcNow);
        Assert.Equal(JobStatus.TimedOut, timeoutFinal.Status);
        Assert.Equal(JobTerminationReason.TimedOut, timeoutFinal.CommittedTerminationReason);
        Assert.NotNull(timeoutFinal.RetainedPlan);
    }

    [Fact]
    public void Fresh_bar_infeasible_problem_fails_with_errors_and_no_plan()
    {
        var problem = Problem([new("p1", Units(101), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create().Value!;
        var optimizer = new BoundedLocalSearchOptimizer();

        var result = optimizer.Optimize(problem, limits);

        Assert.False(result.HasSelectedPlan);
        Assert.Null(result.SelectedPlan);
        Assert.Equal(SolverTerminationReason.Failed, result.SolverTerminationReason);
        Assert.False(result.OptimalityProven);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Guards_reject_null_arguments_and_mismatched_result_metadata()
    {
        var optimizer = new BoundedLocalSearchOptimizer();
        var problem = Problem([new("a", Units(50), 1)], stock: Units(100));
        var limits = EffectiveExecutionLimits.Create().Value!;

        Assert.Throws<ArgumentNullException>(() => { optimizer.Optimize(null!, limits); });
        Assert.Throws<ArgumentNullException>(() => { optimizer.Optimize(problem, null!); });

        var completed = optimizer.Optimize(problem, limits);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new CuttingOptimizationResult(
                null, (SolverTerminationReason)99, "Alg", "1.0.0", 0, 10, null, [], []);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new CuttingOptimizationResult(
                completed.SelectedPlan, SolverTerminationReason.Cancelled,
                completed.AlgorithmName, completed.AlgorithmVersion,
                completed.EvaluationsUsed, completed.WorkBudget, completed.LastCheckpoint, [], []);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new CuttingOptimizationResult(
                completed.SelectedPlan, completed.SolverTerminationReason,
                "OtherAlgorithm", completed.AlgorithmVersion,
                completed.EvaluationsUsed, completed.WorkBudget, completed.LastCheckpoint, [], []);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new CuttingOptimizationResult(
                completed.SelectedPlan, completed.SolverTerminationReason,
                completed.AlgorithmName, "2.0.0",
                completed.EvaluationsUsed, completed.WorkBudget, completed.LastCheckpoint, [], []);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new CuttingOptimizationResult(
                null, SolverTerminationReason.Failed, "Alg", "1.0.0", 11, 10, null, [], []);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new CuttingOptimizationResult(
                null, SolverTerminationReason.Failed, "Alg", "1.0.0", 0, 0, null, [], []);
        });
    }

    private static OptimizationJobState FinalizeJob(
        CuttingProblem problem,
        EffectiveExecutionLimits limits,
        CuttingOptimizationResult result,
        DateTime utcNow)
    {
        var jobId = Guid.NewGuid();
        var attemptId = Guid.NewGuid();
        var job = OptimizationJobState.CreateAccepted(jobId, "idem-" + jobId, "fp", "owner", problem, limits, utcNow);
        job = job.TryClaimAttempt(attemptId, utcNow).Value!;
        job = job.TryCommitStart(
            attemptId, job.FenceToken, result.AlgorithmName, result.AlgorithmVersion, utcNow).Value!;
        var finalized = job.FinalizeTerminalOutcome(
            attemptId,
            job.FenceToken,
            result.SolverTerminationReason,
            result.SelectedPlan,
            TimeSpan.FromMilliseconds(1),
            result.AlgorithmName,
            result.AlgorithmVersion,
            explicitFailureReason: null,
            failureDetail: null,
            utcNow);
        Assert.True(finalized.IsSuccess, finalized.Message);
        return finalized.Value!;
    }

    private static CuttingProblem Problem(
        IEnumerable<RequiredPiece> pieces,
        Length? stock = null,
        Length blade = default,
        Length minimum = default,
        KerfAccountingMode mode = KerfAccountingMode.ActualCut,
        ActualCutBoundaryPolicy policy = ActualCutBoundaryPolicy.RequireFullKerf,
        OptimizationObjective objective = OptimizationObjective.BarsThenWaste)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            stock ?? Units(100),
            blade,
            mode,
            minimum,
            default,
            default,
            policy,
            objective);
        return CuttingProblemFactory.Create("Steel", "Tube", settings, pieces).Value!;
    }

    private static void AssertAllExpandedInstancesPresentOnce(CuttingProblem problem, CuttingPlan plan)
    {
        var expected = new HashSet<(string LineId, long InstanceIndex)>();
        foreach (var row in problem.Pieces)
        {
            for (long i = 0; i < row.Quantity; i++)
            {
                expected.Add((row.LineId!, i));
            }
        }

        var actual = new HashSet<(string LineId, long InstanceIndex)>();
        foreach (var bar in plan.Bars)
        {
            foreach (var placement in bar.Placements)
            {
                Assert.True(actual.Add((placement.LineId, placement.InstanceIndex)));
            }
        }

        Assert.Equal(expected, actual);
    }

    private static void AssertMaterialBalance(CuttingPlan plan)
    {
        foreach (var bar in plan.Bars)
        {
            Assert.Equal(
                bar.Accounting.StockLength.InternalValue,
                bar.Accounting.AccountedMaterialLength.InternalValue);
        }
    }

    private static void AssertPlansIdentical(CuttingPlan expected, CuttingPlan actual)
    {
        Assert.Equal(expected.Totals.UsedBarCount, actual.Totals.UsedBarCount);
        Assert.Equal(expected.Totals.TotalDiscardedInternalUnits, actual.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(expected.Totals.TotalReusableRemnantInternalUnits, actual.Totals.TotalReusableRemnantInternalUnits);
        Assert.Equal(0, CuttingPlanScoring.Compare(expected, actual));
        Assert.Equal(expected.Bars.Count, actual.Bars.Count);

        for (var i = 0; i < expected.Bars.Count; i++)
        {
            Assert.Equal(expected.Bars[i].BarIndex, actual.Bars[i].BarIndex);
            Assert.Equal(expected.Bars[i].Placements.Count, actual.Bars[i].Placements.Count);
            for (var j = 0; j < expected.Bars[i].Placements.Count; j++)
            {
                var left = expected.Bars[i].Placements[j];
                var right = actual.Bars[i].Placements[j];
                Assert.Equal(left.LineId, right.LineId);
                Assert.Equal(left.InstanceIndex, right.InstanceIndex);
                Assert.Equal(left.Length.InternalValue, right.Length.InternalValue);
                Assert.Equal(left.AccountedKerf.InternalValue, right.AccountedKerf.InternalValue);
            }
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency
        {
            get
            {
                return TimeSpan.TicksPerSecond;
            }
        }

        public override long GetTimestamp()
        {
            return _timestamp;
        }

        public void Advance(TimeSpan delta)
        {
            _timestamp = checked(_timestamp + delta.Ticks);
        }
    }

    private sealed class AdvancingTimeProvider : TimeProvider
    {
        private readonly TimeSpan _advanceAmount;
        private readonly int _advanceAfterCall;
        private int _calls;
        private long _timestamp;

        public AdvancingTimeProvider(TimeSpan advanceAmount, int advanceAfterCall)
        {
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

        public override long GetTimestamp()
        {
            _calls++;
            if (_calls >= _advanceAfterCall)
            {
                _timestamp = _advanceAmount.Ticks;
            }

            return _timestamp;
        }
    }

    private sealed class CallbackTimeProvider : TimeProvider
    {
        private readonly int _triggerAtCall;
        private readonly Action _onTrigger;
        private int _calls;

        public CallbackTimeProvider(int triggerAtCall, Action onTrigger)
        {
            _triggerAtCall = triggerAtCall;
            _onTrigger = onTrigger;
        }

        public override long TimestampFrequency
        {
            get
            {
                return TimeSpan.TicksPerSecond;
            }
        }

        public override long GetTimestamp()
        {
            _calls++;
            if (_calls == _triggerAtCall)
            {
                _onTrigger();
            }

            return 0;
        }
    }

    private sealed class TriggeringSeedOptimizer : ICuttingSeedOptimizer
    {
        private readonly ICuttingSeedOptimizer _inner;
        private readonly int _triggerAtCall;
        private readonly Action _onTrigger;

        public TriggeringSeedOptimizer(ICuttingSeedOptimizer inner, int triggerAtCall, Action onTrigger)
        {
            _inner = inner;
            _triggerAtCall = triggerAtCall;
            _onTrigger = onTrigger;
        }

        public int ObservedCheckpoints { get; private set; }

        public CuttingSeedOptimizationResult GenerateSeeds(
            CuttingProblem problem,
            ISeedSearchCheckpoint? checkpoint = null)
        {
            var spy = new TriggeringCheckpoint(this, checkpoint ?? NoOpSeedSearchCheckpoint.Instance);
            return _inner.GenerateSeeds(problem, spy);
        }

        private SeedCheckpointSignal Check(ISeedSearchCheckpoint inner, SeedCheckpointEvent checkpoint)
        {
            ObservedCheckpoints++;
            if (ObservedCheckpoints == _triggerAtCall)
            {
                _onTrigger();
            }

            return inner.Check(checkpoint);
        }

        private sealed class TriggeringCheckpoint : ISeedSearchCheckpoint
        {
            private readonly TriggeringSeedOptimizer _owner;
            private readonly ISeedSearchCheckpoint _inner;

            public TriggeringCheckpoint(TriggeringSeedOptimizer owner, ISeedSearchCheckpoint inner)
            {
                _owner = owner;
                _inner = inner;
            }

            public SeedCheckpointSignal Check(SeedCheckpointEvent checkpoint)
            {
                return _owner.Check(_inner, checkpoint);
            }
        }
    }
}
