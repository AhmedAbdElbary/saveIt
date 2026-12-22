using CuttingOptimizer.Application.Optimization;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using static CuttingOptimizer.UnitTests.SettingsTests;

namespace CuttingOptimizer.UnitTests;

public class DeterministicSeedOptimizerTests
{
    [Fact]
    public void Stock_100_pieces_60_and_35_threshold_10_selects_opposite_seeds_per_objective()
    {
        var optimizer = new DeterministicSeedOptimizer();

        var barsFirstProblem = Problem(
            [new("a", Units(60), 1), new("b", Units(35), 1)],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.BarsThenWaste);
        var barsFirstResult = optimizer.GenerateSeeds(barsFirstProblem);

        Assert.True(barsFirstResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, barsFirstResult.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, barsFirstResult.SelectedPlan!.SolverTerminationReason);
        Assert.False(barsFirstResult.SelectedPlan.OptimalityProven);
        Assert.Equal(DeterministicSeedOptimizer.DefaultAlgorithmName, barsFirstResult.SelectedPlan.AlgorithmName);
        Assert.Equal(DeterministicSeedOptimizer.DefaultAlgorithmVersion, barsFirstResult.SelectedPlan.AlgorithmVersion);
        Assert.Empty(barsFirstResult.Errors);
        Assert.Equal(2, barsFirstResult.Seeds.Count);
        Assert.Equal(SeedCandidateKind.OnePiecePerBar, barsFirstResult.Seeds[0].Kind);
        Assert.Equal(SeedCandidateKind.BestFitDecreasing, barsFirstResult.Seeds[1].Kind);
        Assert.All(barsFirstResult.Seeds, seed => { Assert.Null(seed.Plan.SolverTerminationReason); });

        Assert.Equal(1, barsFirstResult.SelectedPlan.Totals.UsedBarCount);
        Assert.Equal(5, barsFirstResult.SelectedPlan.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(0, barsFirstResult.SelectedPlan.Totals.TotalReusableRemnantInternalUnits);

        var wasteFirstProblem = Problem(
            [new("a", Units(60), 1), new("b", Units(35), 1)],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(10),
            objective: OptimizationObjective.WasteThenBars);
        var wasteFirstResult = optimizer.GenerateSeeds(wasteFirstProblem);

        Assert.True(wasteFirstResult.HasSelectedPlan);
        Assert.Equal(SolverTerminationReason.Completed, wasteFirstResult.SolverTerminationReason);
        Assert.Equal(SolverTerminationReason.Completed, wasteFirstResult.SelectedPlan!.SolverTerminationReason);
        Assert.False(wasteFirstResult.SelectedPlan.OptimalityProven);
        Assert.Equal(2, wasteFirstResult.Seeds.Count);
        Assert.All(wasteFirstResult.Seeds, seed => { Assert.Null(seed.Plan.SolverTerminationReason); });

        Assert.Equal(2, wasteFirstResult.SelectedPlan.Totals.UsedBarCount);
        Assert.Equal(0, wasteFirstResult.SelectedPlan.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(105, wasteFirstResult.SelectedPlan.Totals.TotalReusableRemnantInternalUnits);
    }

    [Fact]
    public void Permuted_rows_and_repeated_runs_produce_identical_plans_and_canonical_order()
    {
        var optimizer = new DeterministicSeedOptimizer();
        RequiredPiece[] orderOne =
        [
            new("a", Units(40), 2),
            new("B", Units(40), 1),
            new("A", Units(40), 2),
            new("z", Units(60), 1)
        ];
        RequiredPiece[] orderTwo =
        [
            new("B", Units(40), 1),
            new("z", Units(60), 1),
            new("a", Units(40), 2),
            new("A", Units(40), 2)
        ];

        var first = optimizer.GenerateSeeds(Problem(orderOne, stock: Units(100)));
        var repeated = optimizer.GenerateSeeds(Problem(orderOne, stock: Units(100)));
        var permuted = optimizer.GenerateSeeds(Problem(orderTwo, stock: Units(100)));

        AssertPlansIdentical(first.SelectedPlan!, repeated.SelectedPlan!);
        AssertPlansIdentical(first.SelectedPlan!, permuted.SelectedPlan!);
        AssertPlansIdentical(first.Seeds[0].Plan, permuted.Seeds[0].Plan);
        AssertPlansIdentical(first.Seeds[1].Plan, permuted.Seeds[1].Plan);

        var expectedCanonicalOrder = new (string LineId, long InstanceIndex, long Length)[]
        {
            ("z", 0, 60),
            ("A", 0, 40),
            ("A", 1, 40),
            ("B", 0, 40),
            ("a", 0, 40),
            ("a", 1, 40)
        };
        var onePieceOrder = first.Seeds[0].Plan.Bars
            .Select(bar =>
            {
                var placed = Assert.Single(bar.Placements);
                return (placed.LineId, placed.InstanceIndex, placed.Length.InternalValue);
            })
            .ToArray();
        Assert.Equal(expectedCanonicalOrder, onePieceOrder);
    }

    [Fact]
    public void Equal_length_different_display_units_sort_by_ordinal_line_id()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var tenMm = LengthOperations.FromInternalUnits(16_000, LengthUnit.Millimeter, allowZero: false);
        var oneCm = LengthOperations.FromInternalUnits(16_000, LengthUnit.Centimeter, allowZero: false);
        var zeroPointZeroOneM = LengthOperations.FromInternalUnits(16_000, LengthUnit.Meter, allowZero: false);

        var problem = Problem(
            [
                new("b", tenMm, 1),
                new("a", zeroPointZeroOneM, 1),
                new("A", oneCm, 1)
            ],
            stock: LengthOperations.FromInternalUnits(160_000, LengthUnit.Millimeter, allowZero: false));

        var result = optimizer.GenerateSeeds(problem);

        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        var order = result.Seeds[0].Plan.Bars
            .Select(bar => Assert.Single(bar.Placements).LineId)
            .ToArray();
        Assert.Equal(["A", "a", "b"], order);
        AssertAllExpandedInstancesPresentOnce(problem, result.Seeds[0].Plan);
        AssertAllExpandedInstancesPresentOnce(problem, result.Seeds[1].Plan);
    }

    [Fact]
    public void Best_fit_decreasing_breaks_bar_ties_by_creation_order()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(60), 1),
                new("c", Units(30), 1)
            ],
            stock: Units(100));

        var result = optimizer.GenerateSeeds(problem);
        var bfd = result.Seeds[1].Plan;

        Assert.Equal(2, bfd.Bars.Count);
        Assert.Equal(["a", "c"], bfd.Bars[0].Placements.Select(p => p.LineId).ToArray());
        Assert.Equal(["b"], bfd.Bars[1].Placements.Select(p => p.LineId).ToArray());
        Assert.Equal(10, bfd.Bars[0].Accounting.RemainingLength.InternalValue);
        Assert.Equal(40, bfd.Bars[1].Accounting.RemainingLength.InternalValue);
    }

    [Fact]
    public void Best_fit_decreasing_breaks_partial_kerf_zero_remainder_ties_by_creation_order()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem(
            [
                new("a", Units(50), 1),
                new("b", Units(50), 1),
                new("c", Units(46), 1)
            ],
            stock: Units(100),
            blade: Units(3),
            mode: KerfAccountingMode.ActualCut,
            policy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);

        var result = optimizer.GenerateSeeds(problem);
        var bfd = result.Seeds[1].Plan;

        Assert.Equal(2, bfd.Bars.Count);
        Assert.Equal(["a", "c"], bfd.Bars[0].Placements.Select(p => p.LineId).ToArray());
        Assert.Equal(0, bfd.Bars[0].Accounting.RemainingLength.InternalValue);
        Assert.Equal(1, bfd.Bars[0].Placements[1].AccountedKerf.InternalValue);
        Assert.Equal(["b"], bfd.Bars[1].Placements.Select(p => p.LineId).ToArray());
        AssertAllExpandedInstancesPresentOnce(problem, result.Seeds[0].Plan);
        AssertAllExpandedInstancesPresentOnce(problem, bfd);
    }

    [Fact]
    public void Best_fit_decreasing_selects_later_tighter_bar_over_earlier_looser_bar()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem(
            [
                new("a", Units(60), 1),
                new("b", Units(50), 1),
                new("c", Units(46), 1),
                new("d", Units(3), 1)
            ],
            stock: Units(100),
            blade: Units(0));

        var result = optimizer.GenerateSeeds(problem);
        var bfd = result.Seeds[1].Plan;

        Assert.Equal(2, bfd.Bars.Count);
        Assert.Equal(["a"], bfd.Bars[0].Placements.Select(p => p.LineId).ToArray());
        Assert.Equal(40, bfd.Bars[0].Accounting.RemainingLength.InternalValue);
        Assert.Equal(["b", "c", "d"], bfd.Bars[1].Placements.Select(p => p.LineId).ToArray());
        Assert.Equal(1, bfd.Bars[1].Accounting.RemainingLength.InternalValue);
        AssertAllExpandedInstancesPresentOnce(problem, bfd);
    }

    [Fact]
    public void Equal_score_seeds_select_first_generated_seed_deterministically()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem(
            [new("a", Units(60), 1), new("b", Units(60), 1)],
            stock: Units(100),
            minimum: Units(10));

        var result = optimizer.GenerateSeeds(problem);

        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        Assert.Equal(0, CuttingPlanScoring.Compare(result.Seeds[0].Plan, result.Seeds[1].Plan));
        AssertPlansIdentical(result.Seeds[0].Plan, result.SelectedPlan!);
        Assert.Equal(SolverTerminationReason.Completed, result.SelectedPlan!.SolverTerminationReason);
    }

    [Fact]
    public void Both_seeds_preserve_all_instances_and_balance_material_across_kerf_trim_and_threshold_fixtures()
    {
        var optimizer = new DeterministicSeedOptimizer();

        var trimmedSettings = new CuttingSettings(
            LengthUnit.Millimeter,
            Units(120),
            Units(3),
            KerfAccountingMode.ActualCut,
            Units(0),
            Units(5),
            Units(5));
        var trimmedProblem = CuttingProblemFactory.Create(
            "Steel",
            "Tube",
            trimmedSettings,
            [new("p1", Units(50), 1), new("p2", Units(54), 1)]).Value!;
        var trimmedResult = optimizer.GenerateSeeds(trimmedProblem);

        Assert.Equal(SolverTerminationReason.Completed, trimmedResult.SolverTerminationReason);
        AssertAllExpandedInstancesPresentOnce(trimmedProblem, trimmedResult.Seeds[0].Plan);
        AssertAllExpandedInstancesPresentOnce(trimmedProblem, trimmedResult.Seeds[1].Plan);
        Assert.Equal(1, trimmedResult.SelectedPlan!.Totals.UsedBarCount);
        Assert.Equal(120, trimmedResult.SelectedPlan.Totals.TotalStockInternalUnits);
        Assert.Equal(10, trimmedResult.SelectedPlan.Totals.TotalTrimsInternalUnits);
        Assert.Equal(104, trimmedResult.SelectedPlan.Totals.TotalPiecesInternalUnits);
        Assert.Equal(6, trimmedResult.SelectedPlan.Totals.TotalAccountedKerfInternalUnits);
        Assert.Equal(0, trimmedResult.SelectedPlan.Totals.TotalRemainingInternalUnits);
        Assert.Equal(16, trimmedResult.SelectedPlan.Totals.TotalDiscardedInternalUnits);

        var exactFitProblem = Problem(
            [new("p1", Units(48), 1), new("p2", Units(49), 1)],
            stock: Units(100),
            blade: Units(3));
        var exactFitResult = optimizer.GenerateSeeds(exactFitProblem);
        Assert.Equal(1, exactFitResult.SelectedPlan!.Totals.UsedBarCount);
        Assert.Equal(97, exactFitResult.SelectedPlan.Totals.TotalPiecesInternalUnits);
        Assert.Equal(3, exactFitResult.SelectedPlan.Totals.TotalAccountedKerfInternalUnits);

        var conservativeProblem = Problem(
            [new("p1", Units(97), 1)],
            stock: Units(100),
            blade: Units(3),
            mode: KerfAccountingMode.ConservativePerPiece,
            policy: ActualCutBoundaryPolicy.RequireFullKerf);
        var conservativeResult = optimizer.GenerateSeeds(conservativeProblem);
        Assert.Equal(SolverTerminationReason.Completed, conservativeResult.SolverTerminationReason);
        Assert.Equal(3, conservativeResult.SelectedPlan!.Totals.TotalAccountedKerfInternalUnits);

        var thresholdEqualProblem = Problem(
            [new("p1", Units(95), 1)],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(5));
        var thresholdEqualResult = optimizer.GenerateSeeds(thresholdEqualProblem);
        Assert.Equal(5, thresholdEqualResult.SelectedPlan!.Totals.TotalReusableRemnantInternalUnits);
        Assert.Equal(0, thresholdEqualResult.SelectedPlan.Totals.TotalScrapInternalUnits);
        Assert.Equal(0, thresholdEqualResult.SelectedPlan.Totals.TotalDiscardedInternalUnits);

        var scrapProblem = Problem(
            [new("p1", Units(96), 1)],
            stock: Units(100),
            blade: Units(0),
            minimum: Units(5));
        var scrapResult = optimizer.GenerateSeeds(scrapProblem);
        Assert.Equal(0, scrapResult.SelectedPlan!.Totals.TotalReusableRemnantInternalUnits);
        Assert.Equal(4, scrapResult.SelectedPlan.Totals.TotalScrapInternalUnits);
        Assert.Equal(4, scrapResult.SelectedPlan.Totals.TotalDiscardedInternalUnits);
    }

    [Fact]
    public void Checkpoint_hook_emits_deterministic_sequence_across_all_stages()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var spy = new RecordingCheckpoint();

        var result = optimizer.GenerateSeeds(problem, spy);

        Assert.Equal(SolverTerminationReason.Completed, result.SolverTerminationReason);
        var expected = new[]
        {
            new SeedCheckpointEvent(SeedCheckpointStage.DemandExpansion, null),
            new SeedCheckpointEvent(SeedCheckpointStage.DemandExpansion, null),
            new SeedCheckpointEvent(SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.OnePiecePerBar),
            new SeedCheckpointEvent(SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.OnePiecePerBar),
            new SeedCheckpointEvent(SeedCheckpointStage.CandidateValidation, SeedCandidateKind.OnePiecePerBar),
            new SeedCheckpointEvent(SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.BestFitDecreasing),
            new SeedCheckpointEvent(SeedCheckpointStage.PlacementEvaluation, SeedCandidateKind.BestFitDecreasing),
            new SeedCheckpointEvent(SeedCheckpointStage.CandidateValidation, SeedCandidateKind.BestFitDecreasing),
            new SeedCheckpointEvent(SeedCheckpointStage.CandidateSelection, null)
        };
        Assert.Equal(expected, spy.Events);
    }

    [Theory]
    [InlineData(SeedCheckpointSignal.WorkBudgetExhausted, SolverTerminationReason.WorkBudgetExhausted, 1)]
    [InlineData(SeedCheckpointSignal.Cancelled, SolverTerminationReason.Cancelled, 3)]
    [InlineData(SeedCheckpointSignal.TimedOut, SolverTerminationReason.TimedOut, 5)]
    public void Stop_before_first_seed_validates_halts_immediately_with_no_plan(
        SeedCheckpointSignal signal,
        SolverTerminationReason expectedReason,
        int stopAtCall)
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var spy = new RecordingCheckpoint(stopAtCall, signal);

        var result = optimizer.GenerateSeeds(problem, spy);

        Assert.False(result.HasSelectedPlan);
        Assert.Null(result.SelectedPlan);
        Assert.Equal(expectedReason, result.SolverTerminationReason);
        Assert.Empty(result.Seeds);
        Assert.Empty(result.Errors);
        Assert.Equal(stopAtCall, spy.Events.Count);
    }

    [Theory]
    [InlineData(SeedCheckpointSignal.WorkBudgetExhausted, SolverTerminationReason.WorkBudgetExhausted, 6)]
    [InlineData(SeedCheckpointSignal.Cancelled, SolverTerminationReason.Cancelled, 8)]
    [InlineData(SeedCheckpointSignal.TimedOut, SolverTerminationReason.TimedOut, 9)]
    public void Stop_after_first_seed_validates_retains_incumbent_with_matching_termination_reason(
        SeedCheckpointSignal signal,
        SolverTerminationReason expectedReason,
        int stopAtCall)
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem([new("a", Units(60), 1), new("b", Units(35), 1)], stock: Units(100));
        var spy = new RecordingCheckpoint(stopAtCall, signal);

        var result = optimizer.GenerateSeeds(problem, spy);

        Assert.True(result.HasSelectedPlan);
        Assert.Equal(expectedReason, result.SolverTerminationReason);
        Assert.Equal(expectedReason, result.SelectedPlan!.SolverTerminationReason);
        Assert.False(result.SelectedPlan.OptimalityProven);
        Assert.Equal(stopAtCall, spy.Events.Count);
        Assert.Equal(SeedCandidateKind.OnePiecePerBar, result.Seeds[0].Kind);
        Assert.All(result.Seeds, seed => { Assert.Null(seed.Plan.SolverTerminationReason); });
        AssertPlansIdentical(result.Seeds[0].Plan, result.SelectedPlan);
        AssertAllExpandedInstancesPresentOnce(problem, result.SelectedPlan);
    }

    [Theory]
    [InlineData(100, 3, KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, 99, 0, 0)]
    [InlineData(100, 3, KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, 100, 0, 0)]
    [InlineData(10, 0, KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, 1, 5, 5)]
    public void Structurally_valid_but_fresh_bar_infeasible_demand_fails_without_partial_plan(
        long stock,
        long blade,
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy policy,
        long piece,
        long startTrim,
        long endTrim)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Units(stock),
            Units(blade),
            mode,
            Units(0),
            Units(startTrim),
            Units(endTrim),
            policy);
        var problem = CuttingProblemFactory.Create("Steel", "Tube", settings, [new("p1", Units(piece), 1)]).Value!;
        var optimizer = new DeterministicSeedOptimizer();

        var result = optimizer.GenerateSeeds(problem);

        Assert.False(result.HasSelectedPlan);
        Assert.Null(result.SelectedPlan);
        Assert.Equal(SolverTerminationReason.Failed, result.SolverTerminationReason);
        Assert.Empty(result.Seeds);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Guards_reject_null_problem_undefined_checkpoint_signal_and_mismatched_result_reason()
    {
        var optimizer = new DeterministicSeedOptimizer();
        var problem = Problem([new("a", Units(50), 1)], stock: Units(100));

        Assert.Throws<ArgumentNullException>(() => { optimizer.GenerateSeeds(null!); });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            optimizer.GenerateSeeds(problem, new RecordingCheckpoint(1, (SeedCheckpointSignal)99));
        });

        var completed = optimizer.GenerateSeeds(problem);
        Assert.Throws<ArgumentException>(() =>
        {
            _ = new CuttingSeedOptimizationResult(
                completed.SelectedPlan,
                SolverTerminationReason.Cancelled,
                completed.Seeds,
                []);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = new CuttingSeedOptimizationResult(null, (SolverTerminationReason)99, [], []);
        });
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

    private static void AssertPlansIdentical(CuttingPlan expected, CuttingPlan actual)
    {
        Assert.Equal(expected.Totals.UsedBarCount, actual.Totals.UsedBarCount);
        Assert.Equal(expected.Totals.TotalPieceCount, actual.Totals.TotalPieceCount);
        Assert.Equal(expected.Totals.TotalStockInternalUnits, actual.Totals.TotalStockInternalUnits);
        Assert.Equal(expected.Totals.TotalStartTrimInternalUnits, actual.Totals.TotalStartTrimInternalUnits);
        Assert.Equal(expected.Totals.TotalEndTrimInternalUnits, actual.Totals.TotalEndTrimInternalUnits);
        Assert.Equal(expected.Totals.TotalPiecesInternalUnits, actual.Totals.TotalPiecesInternalUnits);
        Assert.Equal(expected.Totals.TotalAccountedKerfInternalUnits, actual.Totals.TotalAccountedKerfInternalUnits);
        Assert.Equal(expected.Totals.TotalRemainingInternalUnits, actual.Totals.TotalRemainingInternalUnits);
        Assert.Equal(expected.Totals.TotalReusableRemnantInternalUnits, actual.Totals.TotalReusableRemnantInternalUnits);
        Assert.Equal(expected.Totals.TotalScrapInternalUnits, actual.Totals.TotalScrapInternalUnits);
        Assert.Equal(expected.Totals.TotalDiscardedInternalUnits, actual.Totals.TotalDiscardedInternalUnits);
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

    private sealed class RecordingCheckpoint : ISeedSearchCheckpoint
    {
        private readonly int? _stopAtCall;
        private readonly SeedCheckpointSignal _stopSignal;

        public RecordingCheckpoint(int? stopAtCall = null, SeedCheckpointSignal stopSignal = SeedCheckpointSignal.Continue)
        {
            _stopAtCall = stopAtCall;
            _stopSignal = stopSignal;
        }

        public List<SeedCheckpointEvent> Events { get; } = new();

        public SeedCheckpointSignal Check(SeedCheckpointEvent checkpoint)
        {
            Events.Add(checkpoint);
            if (_stopAtCall.HasValue && Events.Count == _stopAtCall.Value)
            {
                return _stopSignal;
            }

            return SeedCheckpointSignal.Continue;
        }
    }
}
