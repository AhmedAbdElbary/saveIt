using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using static CuttingOptimizer.UnitTests.SettingsTests;

namespace CuttingOptimizer.UnitTests;

public class CuttingPlanValidationTests
{
    [Fact]
    public void Plan_and_candidate_models_expose_no_public_setters()
    {
        var types = new[]
        {
            typeof(CuttingPlan),
            typeof(CuttingPlanBar),
            typeof(PlacedPiece),
            typeof(CuttingPlanTotals),
            typeof(CuttingPlanCandidate),
            typeof(CandidateBar),
            typeof(CandidatePlacement)
        };

        foreach (var type in types)
        {
            Assert.All(type.GetProperties(), property =>
            {
                Assert.False(property.SetMethod?.IsPublic ?? false);
            });
        }
    }

    [Fact]
    public void Valid_plan_preserves_immutable_snapshots_metadata_and_material_balance()
    {
        var problem = Problem([new("line-1", Units(48), 1), new("line-2", Units(49), 1)], blade: Units(3));
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("line-1", 0, Units(48)), new("line-2", 0, Units(49))])],
            "  HeuristicA  ",
            " 1.0.0 ",
            SolverTerminationReason.Completed);

        var result = CuttingPlanValidator.Validate(problem, candidate);

        Assert.True(result.IsSuccess);
        var plan = result.Value!;
        Assert.Equal("Steel", plan.Material);
        Assert.Equal("Tube", plan.Profile);
        Assert.Same(problem.Settings, plan.Settings);
        Assert.Same(problem.Pieces, plan.Pieces);
        Assert.Equal("HeuristicA", plan.AlgorithmName);
        Assert.Equal("1.0.0", plan.AlgorithmVersion);
        Assert.Equal(SolverTerminationReason.Completed, plan.SolverTerminationReason);
        Assert.False(plan.OptimalityProven);

        var bar = Assert.Single(plan.Bars);
        Assert.Equal(0, bar.BarIndex);
        Assert.Equal(97, bar.Accounting.PiecesLength.InternalValue);
        Assert.Equal(3, bar.Accounting.AccountedKerf.InternalValue);
        Assert.Equal(0, bar.Accounting.RemainingLength.InternalValue);
        Assert.Equal(100, bar.Accounting.AccountedMaterialLength.InternalValue);
        Assert.Equal(2, bar.Placements.Count);
        Assert.Equal(3, bar.Placements[0].AccountedKerf.InternalValue);
        Assert.Equal(0, bar.Placements[1].AccountedKerf.InternalValue);

        Assert.Equal(1, plan.Totals.UsedBarCount);
        Assert.Equal(2, plan.Totals.TotalPieceCount);
        Assert.Equal(100, plan.Totals.TotalStockInternalUnits);
        Assert.Equal(97, plan.Totals.TotalPiecesInternalUnits);
        Assert.Equal(3, plan.Totals.TotalAccountedKerfInternalUnits);
        Assert.Equal(0, plan.Totals.TotalRemainingInternalUnits);
        Assert.Equal(0, plan.Totals.TotalReusableRemnantInternalUnits);
        Assert.Equal(0, plan.Totals.TotalScrapInternalUnits);
        Assert.Equal(3, plan.Totals.TotalDiscardedInternalUnits);
        Assert.Throws<NotSupportedException>(() =>
        {
            ((IList<CuttingPlanBar>)plan.Bars).Clear();
        });
        Assert.Throws<NotSupportedException>(() =>
        {
            ((IList<PlacedPiece>)bar.Placements).Clear();
        });
    }

    [Theory]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, 100, true, 0)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, 97, true, 3)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, 99, false, 0)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, 100, true, 0)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, 97, true, 3)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, 99, true, 1)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, 97, true, 3)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, 99, false, 0)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, 100, false, 0)]
    public void Replays_all_kerf_accounting_and_boundary_policy_fixtures(
        KerfAccountingMode mode,
        ActualCutBoundaryPolicy policy,
        long pieceLength,
        bool expectedValid,
        long expectedKerf)
    {
        var problem = Problem([new("p1", Units(pieceLength), 1)], blade: Units(3), mode: mode, policy: policy);
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("p1", 0, Units(pieceLength))])],
            "HeuristicA",
            "1.0.0");

        var result = CuttingPlanValidator.Validate(problem, candidate);

        Assert.Equal(expectedValid, result.IsSuccess);
        if (expectedValid)
        {
            Assert.Equal(expectedKerf, result.Value!.Totals.TotalAccountedKerfInternalUnits);
        }
    }

    [Fact]
    public void Trimmed_bar_50_and_54_on_120_with_trims_5_and_5_balances_all_material()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter, Units(120), Units(3), KerfAccountingMode.ActualCut, Units(0), Units(5), Units(5));
        var problem = CuttingProblemFactory.Create("Steel", "Tube", settings,
            [new("a", Units(50), 1), new("b", Units(54), 1)]).Value!;
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("a", 0, Units(50)), new("b", 0, Units(54))])],
            "HeuristicA",
            "1.0.0");

        var result = CuttingPlanValidator.Validate(problem, candidate);

        Assert.True(result.IsSuccess);
        var totals = result.Value!.Totals;
        Assert.Equal(120, totals.TotalStockInternalUnits);
        Assert.Equal(5, totals.TotalStartTrimInternalUnits);
        Assert.Equal(5, totals.TotalEndTrimInternalUnits);
        Assert.Equal(10, totals.TotalTrimsInternalUnits);
        Assert.Equal(104, totals.TotalPiecesInternalUnits);
        Assert.Equal(6, totals.TotalAccountedKerfInternalUnits);
        Assert.Equal(0, totals.TotalRemainingInternalUnits);
        Assert.Equal(16, totals.TotalDiscardedInternalUnits);
    }

    [Theory]
    [InlineData(96, 0, 4, 4)]
    [InlineData(95, 5, 0, 0)]
    [InlineData(94, 6, 0, 0)]
    [InlineData(100, 0, 0, 0)]
    public void Zero_kerf_and_threshold_equality_classify_remainders_accurately(
        long pieceLength,
        long expectedReusable,
        long expectedScrap,
        long expectedDiscarded)
    {
        var problem = Problem([new("p", Units(pieceLength), 1)], blade: Units(0), minimum: Units(5));
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("p", 0, Units(pieceLength))])],
            "HeuristicA",
            "1.0.0");

        var result = CuttingPlanValidator.Validate(problem, candidate);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedReusable, result.Value!.Totals.TotalReusableRemnantInternalUnits);
        Assert.Equal(expectedScrap, result.Value.Totals.TotalScrapInternalUnits);
        Assert.Equal(expectedDiscarded, result.Value.Totals.TotalDiscardedInternalUnits);
    }

    [Fact]
    public void Duplicate_instance_masking_missing_equal_length_instance_is_rejected()
    {
        var sameLineProblem = Problem([new("A", Units(50), 2)]);
        var sameLineDuplicate = CuttingPlanCandidate.FromProblem(
            sameLineProblem,
            [new([new("A", 0, Units(50)), new("A", 0, Units(50))])],
            "HeuristicA",
            "1.0.0");

        var sameLineResult = CuttingPlanValidator.Validate(sameLineProblem, sameLineDuplicate);
        Assert.False(sameLineResult.IsSuccess);
        Assert.Contains(sameLineResult.Errors, error => error.Reason.Contains("duplicates", StringComparison.Ordinal));
        Assert.Contains(sameLineResult.Errors, error => error.Reason.Contains("fulfill", StringComparison.Ordinal));

        var crossLineProblem = Problem([new("A", Units(50), 1), new("B", Units(50), 1)]);
        var crossLineDuplicate = CuttingPlanCandidate.FromProblem(
            crossLineProblem,
            [new([new("A", 0, Units(50)), new("A", 0, Units(50))])],
            "HeuristicA",
            "1.0.0");

        var crossLineResult = CuttingPlanValidator.Validate(crossLineProblem, crossLineDuplicate);
        Assert.False(crossLineResult.IsSuccess);
        Assert.Contains(crossLineResult.Errors, error => error.Reason.Contains("duplicates", StringComparison.Ordinal));
    }

    [Fact]
    public void Rejects_missing_extra_out_of_range_case_mismatched_and_wrong_length_instances()
    {
        var problem = Problem([new("LineA", Units(40), 2)]);

        var missing = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("LineA", 0, Units(40))])],
            "HeuristicA",
            "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, missing).IsSuccess);

        var unknownLine = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("LineA", 0, Units(40)), new("LineA", 1, Units(40)), new("LineB", 0, Units(40))])],
            "HeuristicA",
            "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, unknownLine).IsSuccess);

        var caseMismatch = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("linea", 0, Units(40)), new("LineA", 1, Units(40))])],
            "HeuristicA",
            "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, caseMismatch).IsSuccess);

        var negativeIndex = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("LineA", -1, Units(40)), new("LineA", 1, Units(40))])],
            "HeuristicA",
            "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, negativeIndex).IsSuccess);

        var indexTooHigh = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("LineA", 0, Units(40)), new("LineA", 2, Units(40))])],
            "HeuristicA",
            "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, indexTooHigh).IsSuccess);

        var wrongLength = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("LineA", 0, Units(39)), new("LineA", 1, Units(40))])],
            "HeuristicA",
            "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, wrongLength).IsSuccess);
    }

    [Fact]
    public void Equivalent_display_unit_on_placement_matches_physical_length()
    {
        var problem = Problem([new("A", Units(16_000), 1)], stock: Units(16_000));
        var cmLength = LengthOperations.FromInternalUnits(16_000, LengthUnit.Centimeter, allowZero: false);
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("A", 0, cmLength)])],
            "HeuristicA",
            "1.0.0");

        Assert.True(CuttingPlanValidator.Validate(problem, candidate).IsSuccess);
    }

    [Fact]
    public void Rejects_altered_kerf_settings_incompatible_material_profile_and_inconsistent_claimed_totals()
    {
        var problem = Problem([new("A", Units(50), 1)], blade: Units(3));
        var validBars = new[] { new CandidateBar([new("A", 0, Units(50))]) };

        var alteredKerfSettings = Settings(blade: Units(0));
        var alteredKerfCandidate = new CuttingPlanCandidate(
            problem.Material, problem.Profile, alteredKerfSettings, validBars, "HeuristicA", "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, alteredKerfCandidate).IsSuccess);

        var wrongUnitSettings = new CuttingSettings(
            LengthUnit.Centimeter, Units(100), Units(3), KerfAccountingMode.ActualCut, Units(0));
        var wrongUnitCandidate = new CuttingPlanCandidate(
            problem.Material, problem.Profile, wrongUnitSettings, validBars, "HeuristicA", "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, wrongUnitCandidate).IsSuccess);

        var wrongMaterial = new CuttingPlanCandidate(
            "Aluminum", problem.Profile, problem.Settings, validBars, "HeuristicA", "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, wrongMaterial).IsSuccess);

        var wrongProfile = new CuttingPlanCandidate(
            problem.Material, "tube", problem.Settings, validBars, "HeuristicA", "1.0.0");
        Assert.False(CuttingPlanValidator.Validate(problem, wrongProfile).IsSuccess);

        var validPlan = CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "1.0.0")).Value!;
        var exactTotals = validPlan.Totals;
        Assert.True(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "1.0.0", claimedTotals: exactTotals)).IsSuccess);

        var tamperedKerfTotals = new CuttingPlanTotals(
            exactTotals.UsedBarCount,
            exactTotals.TotalPieceCount,
            exactTotals.TotalStockInternalUnits,
            exactTotals.TotalStartTrimInternalUnits,
            exactTotals.TotalEndTrimInternalUnits,
            exactTotals.TotalPiecesInternalUnits,
            exactTotals.TotalAccountedKerfInternalUnits + 1,
            exactTotals.TotalRemainingInternalUnits,
            exactTotals.TotalReusableRemnantInternalUnits,
            exactTotals.TotalScrapInternalUnits,
            exactTotals.TotalDiscardedInternalUnits);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "1.0.0", claimedTotals: tamperedKerfTotals)).IsSuccess);

        var tamperedTrimTotals = new CuttingPlanTotals(
            exactTotals.UsedBarCount,
            exactTotals.TotalPieceCount,
            exactTotals.TotalStockInternalUnits,
            1,
            exactTotals.TotalEndTrimInternalUnits,
            exactTotals.TotalPiecesInternalUnits,
            exactTotals.TotalAccountedKerfInternalUnits,
            exactTotals.TotalRemainingInternalUnits,
            exactTotals.TotalReusableRemnantInternalUnits,
            exactTotals.TotalScrapInternalUnits,
            exactTotals.TotalDiscardedInternalUnits);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "1.0.0", claimedTotals: tamperedTrimTotals)).IsSuccess);
    }

    [Fact]
    public void Rejects_partial_feasible_claims_optimality_claims_empty_bars_and_null_inputs()
    {
        var problem = Problem([new("A", Units(50), 1)]);
        var validBars = new[] { new CandidateBar([new("A", 0, Units(50))]) };

        Assert.False(CuttingPlanValidator.Validate(null, null).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem, null).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "1.0.0", isComplete: false)).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "1.0.0", optimalityProven: true)).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, [new([])], "HeuristicA", "1.0.0")).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, [null], "HeuristicA", "1.0.0")).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, [new([null])], "HeuristicA", "1.0.0")).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, " ", "1.0.0")).IsSuccess);
        Assert.False(CuttingPlanValidator.Validate(problem,
            CuttingPlanCandidate.FromProblem(problem, validBars, "HeuristicA", "")).IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SolverTerminationReason.Completed)]
    [InlineData(SolverTerminationReason.WorkBudgetExhausted)]
    [InlineData(SolverTerminationReason.Cancelled)]
    [InlineData(SolverTerminationReason.TimedOut)]
    [InlineData(SolverTerminationReason.Failed)]
    public void Preserves_valid_raw_solver_termination_reason_including_absent(SolverTerminationReason? reason)
    {
        var problem = Problem([new("A", Units(50), 1)]);
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("A", 0, Units(50))])],
            "HeuristicA",
            "1.0.0",
            reason);

        var result = CuttingPlanValidator.Validate(problem, candidate);

        Assert.True(result.IsSuccess);
        Assert.Equal(reason, result.Value!.SolverTerminationReason);
        Assert.False(result.Value.OptimalityProven);
    }

    [Fact]
    public void Rejects_undefined_solver_termination_reason()
    {
        var problem = Problem([new("A", Units(50), 1)]);
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("A", 0, Units(50))])],
            "HeuristicA",
            "1.0.0",
            (SolverTerminationReason)99);

        Assert.False(CuttingPlanValidator.Validate(problem, candidate).IsSuccess);
    }

    [Fact]
    public void Aggregate_totals_may_exceed_individual_10km_limit_without_overflow()
    {
        var max = Units(LengthOperations.MaxInternalUnits);
        var problem = Problem([new("A", max, 2)], stock: max);
        var candidate = CuttingPlanCandidate.FromProblem(
            problem,
            [new([new("A", 0, max)]), new([new("A", 1, max)])],
            "HeuristicA",
            "1.0.0");

        var result = CuttingPlanValidator.Validate(problem, candidate);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Totals.UsedBarCount);
        Assert.Equal(32_000_000_000L, result.Value.Totals.TotalStockInternalUnits);
        Assert.Equal(32_000_000_000L, result.Value.Totals.TotalPiecesInternalUnits);
    }

    [Fact]
    public void Excess_or_unbounded_bars_stop_immediately_at_demanded_instance_count()
    {
        var problem = Problem([new("A", Units(50), 2)]);
        var consumed = 0;
        var disposed = false;
        IEnumerable<CandidateBar?> InfiniteBars()
        {
            try
            {
                while (true)
                {
                    consumed++;
                    if (consumed > 3)
                    {
                        throw new InvalidOperationException("Bar enumeration was not bounded.");
                    }
                    yield return null;
                }
            }
            finally
            {
                disposed = true;
            }
        }

        var result = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, InfiniteBars(), "HeuristicA", "1.0.0"));

        Assert.False(result.IsSuccess);
        Assert.Equal(3, consumed);
        Assert.True(disposed);
        Assert.Contains(result.Errors, error => error.Field == "candidate.bars[2]");
    }

    [Fact]
    public void Unbounded_duplicate_placements_stop_immediately_on_first_invalid_entry()
    {
        var problem = Problem([new("A", Units(50), 2)]);
        var consumed = 0;
        var disposed = false;
        IEnumerable<CandidatePlacement?> RepeatedPlacements()
        {
            try
            {
                while (true)
                {
                    consumed++;
                    if (consumed > 2)
                    {
                        throw new InvalidOperationException("Placement enumeration was not bounded.");
                    }
                    yield return new CandidatePlacement("A", 0, Units(50));
                }
            }
            finally
            {
                disposed = true;
            }
        }

        var result = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, [new(RepeatedPlacements())], "HeuristicA", "1.0.0"));

        Assert.False(result.IsSuccess);
        Assert.Equal(2, consumed);
        Assert.True(disposed);
        Assert.Contains(result.Errors, error => error.Field == "candidate.bars[0].placements[1].instanceIndex");
        Assert.DoesNotContain(result.Errors, error => error.Reason.Contains("at least one placement", StringComparison.Ordinal));
    }

    private static CuttingProblem Problem(
        IEnumerable<RequiredPiece> pieces,
        Length? stock = null,
        Length blade = default,
        Length minimum = default,
        KerfAccountingMode mode = KerfAccountingMode.ActualCut,
        ActualCutBoundaryPolicy policy = ActualCutBoundaryPolicy.RequireFullKerf)
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            stock ?? Units(100),
            blade,
            mode,
            minimum,
            default,
            default,
            policy);
        return CuttingProblemFactory.Create("Steel", "Tube", settings, pieces).Value!;
    }
}
