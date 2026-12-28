using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Lexicographic objective scoring and deterministic tie-preserving ranking for validated plans.</summary>
public static class CuttingPlanScoring
{
    /// <summary>Compares two plans lexicographically under their shared optimization objective.</summary>
    public static int Compare(CuttingPlan left, CuttingPlan right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Settings.Objective != right.Settings.Objective)
        {
            throw new ArgumentException("Plans with different optimization objectives cannot be compared.", nameof(right));
        }
        var (leftPrimary, leftSecondary) = GetScoreComponents(left);
        var (rightPrimary, rightSecondary) = GetScoreComponents(right);
        var primaryComparison = leftPrimary.CompareTo(rightPrimary);
        return primaryComparison != 0 ? primaryComparison : leftSecondary.CompareTo(rightSecondary);
    }

    /// <summary>Selects the highest-ranked candidate, preserving the first candidate on equal scores.</summary>
    public static CuttingPlan SelectBest(IEnumerable<CuttingPlan> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        CuttingPlan? best = null;
        foreach (var candidate in candidates)
        {
            ArgumentNullException.ThrowIfNull(candidate, nameof(candidates));
            if (best is null || Compare(candidate, best) < 0)
            {
                best = candidate;
            }
        }
        return best ?? throw new ArgumentException("At least one candidate plan is required.", nameof(candidates));
    }

    /// <summary>Returns candidates stably ordered from best to worst under their shared objective.</summary>
    public static IReadOnlyList<CuttingPlan> Rank(IEnumerable<CuttingPlan> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = new List<CuttingPlan>();
        foreach (var candidate in candidates)
        {
            ArgumentNullException.ThrowIfNull(candidate, nameof(candidates));
            if (list.Count > 0 && candidate.Settings.Objective != list[0].Settings.Objective)
            {
                throw new ArgumentException("Plans with different optimization objectives cannot be compared.", nameof(candidates));
            }
            list.Add(candidate);
        }
        return Array.AsReadOnly(list.OrderBy(static plan => plan, Comparer<CuttingPlan>.Create(Compare)).ToArray());
    }

    private static (long Primary, long Secondary) GetScoreComponents(CuttingPlan plan)
    {
        return plan.Settings.Objective == OptimizationObjective.BarsThenWaste
            ? (plan.Totals.UsedBarCount, plan.Totals.TotalDiscardedInternalUnits)
            : (plan.Totals.TotalDiscardedInternalUnits, plan.Totals.UsedBarCount);
    }
}
