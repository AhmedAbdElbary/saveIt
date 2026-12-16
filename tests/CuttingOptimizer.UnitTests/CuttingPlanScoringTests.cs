using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using static CuttingOptimizer.UnitTests.SettingsTests;

namespace CuttingOptimizer.UnitTests;

public class CuttingPlanScoringTests
{
    [Fact]
    public void Stock_60_and_35_candidates_rank_in_opposite_order_for_the_two_objectives()
    {
        var oneBarSettings = new CuttingSettings(
            LengthUnit.Millimeter, Units(100), Units(0), KerfAccountingMode.ActualCut,
            Units(10), default, default, ActualCutBoundaryPolicy.RequireFullKerf, OptimizationObjective.BarsThenWaste);
        var oneBarProblem = CuttingProblemFactory.Create("Steel", "Tube", oneBarSettings,
            [new("a", Units(60), 1), new("b", Units(35), 1)]).Value!;

        var barsFirstSingle = BuildPlan(oneBarProblem, "SingleBar",
            [new([new("a", 0, Units(60)), new("b", 0, Units(35))])]);
        var barsFirstTwo = BuildPlan(oneBarProblem, "TwoBars",
            [new([new("a", 0, Units(60))]), new([new("b", 0, Units(35))])]);

        Assert.Equal(1, barsFirstSingle.Totals.UsedBarCount);
        Assert.Equal(5, barsFirstSingle.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(0, barsFirstSingle.Totals.TotalReusableRemnantInternalUnits);

        Assert.Equal(2, barsFirstTwo.Totals.UsedBarCount);
        Assert.Equal(0, barsFirstTwo.Totals.TotalDiscardedInternalUnits);
        Assert.Equal(105, barsFirstTwo.Totals.TotalReusableRemnantInternalUnits);

        Assert.True(CuttingPlanScoring.Compare(barsFirstSingle, barsFirstTwo) < 0);
        Assert.Same(barsFirstSingle, CuttingPlanScoring.SelectBest([barsFirstTwo, barsFirstSingle]));
        Assert.Equal([barsFirstSingle, barsFirstTwo], CuttingPlanScoring.Rank([barsFirstTwo, barsFirstSingle]));

        var wasteFirstSettings = new CuttingSettings(
            LengthUnit.Millimeter, Units(100), Units(0), KerfAccountingMode.ActualCut,
            Units(10), default, default, ActualCutBoundaryPolicy.RequireFullKerf, OptimizationObjective.WasteThenBars);
        var wasteFirstProblem = CuttingProblemFactory.Create("Steel", "Tube", wasteFirstSettings,
            [new("a", Units(60), 1), new("b", Units(35), 1)]).Value!;

        var wasteFirstSingle = BuildPlan(wasteFirstProblem, "SingleBar",
            [new([new("a", 0, Units(60)), new("b", 0, Units(35))])]);
        var wasteFirstTwo = BuildPlan(wasteFirstProblem, "TwoBars",
            [new([new("a", 0, Units(60))]), new([new("b", 0, Units(35))])]);

        Assert.True(CuttingPlanScoring.Compare(wasteFirstTwo, wasteFirstSingle) < 0);
        Assert.Same(wasteFirstTwo, CuttingPlanScoring.SelectBest([wasteFirstSingle, wasteFirstTwo]));
        Assert.Equal([wasteFirstTwo, wasteFirstSingle], CuttingPlanScoring.Rank([wasteFirstSingle, wasteFirstTwo]));
    }

    [Fact]
    public void Equal_scores_tie_and_keep_first_candidate_deterministically()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter, Units(100), Units(0), KerfAccountingMode.ActualCut, Units(0));
        var problem = CuttingProblemFactory.Create("Steel", "Tube", settings,
            [new("a", Units(40), 1), new("b", Units(50), 1)]).Value!;

        var firstOrder = BuildPlan(problem, "First",
            [new([new("a", 0, Units(40)), new("b", 0, Units(50))])]);
        var secondOrder = BuildPlan(problem, "Second",
            [new([new("b", 0, Units(50)), new("a", 0, Units(40))])]);

        Assert.Equal(0, CuttingPlanScoring.Compare(firstOrder, secondOrder));
        Assert.Same(firstOrder, CuttingPlanScoring.SelectBest([firstOrder, secondOrder]));
        Assert.Same(secondOrder, CuttingPlanScoring.SelectBest([secondOrder, firstOrder]));
        Assert.Equal([firstOrder, secondOrder], CuttingPlanScoring.Rank([firstOrder, secondOrder]));
        Assert.Equal([secondOrder, firstOrder], CuttingPlanScoring.Rank([secondOrder, firstOrder]));
    }

    [Fact]
    public void Scoring_guards_against_nulls_empty_selection_and_mismatched_objectives()
    {
        var barsProblem = CuttingProblemFactory.Create("Steel", "Tube",
            Settings(objective: OptimizationObjective.BarsThenWaste), [new("a", Units(50), 1)]).Value!;
        var wasteProblem = CuttingProblemFactory.Create("Steel", "Tube",
            Settings(objective: OptimizationObjective.WasteThenBars), [new("a", Units(50), 1)]).Value!;

        var barsPlan = BuildPlan(barsProblem, "Bars", [new([new("a", 0, Units(50))])]);
        var wastePlan = BuildPlan(wasteProblem, "Waste", [new([new("a", 0, Units(50))])]);

        Assert.Throws<ArgumentNullException>(() => { CuttingPlanScoring.Compare(null!, barsPlan); });
        Assert.Throws<ArgumentNullException>(() => { CuttingPlanScoring.Compare(barsPlan, null!); });
        Assert.Throws<ArgumentNullException>(() => { CuttingPlanScoring.SelectBest(null!); });
        Assert.Throws<ArgumentNullException>(() => { CuttingPlanScoring.SelectBest([null!]); });
        Assert.Throws<ArgumentNullException>(() => { CuttingPlanScoring.Rank(null!); });
        Assert.Throws<ArgumentNullException>(() => { CuttingPlanScoring.Rank([null!]); });
        Assert.Throws<ArgumentException>(() => { CuttingPlanScoring.SelectBest([]); });
        Assert.Empty(CuttingPlanScoring.Rank([]));
        Assert.Throws<ArgumentException>(() => { CuttingPlanScoring.Compare(barsPlan, wastePlan); });
        Assert.Throws<ArgumentException>(() => { CuttingPlanScoring.Rank([barsPlan, wastePlan]); });
    }

    private static CuttingPlan BuildPlan(CuttingProblem problem, string algorithmName, IEnumerable<CandidateBar> bars)
    {
        var result = CuttingPlanValidator.Validate(
            problem,
            CuttingPlanCandidate.FromProblem(problem, bars, algorithmName, "1.0.0"));
        Assert.True(result.IsSuccess);
        return result.Value!;
    }
}
