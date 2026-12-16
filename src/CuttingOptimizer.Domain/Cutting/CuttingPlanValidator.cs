using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Validates full cutting plans by replaying every bar through <see cref="CuttingBar"/>.</summary>
public static class CuttingPlanValidator
{
    /// <summary>Validates demand coverage, metadata, settings, claimed totals, and bar accounting.</summary>
    public static CreationResult<CuttingPlan> Validate(CuttingProblem? problem, CuttingPlanCandidate? candidate)
    {
        var errors = new List<ValidationError>();
        if (problem is null)
        {
            errors.Add(new("problem", "Cutting problem is required."));
        }
        if (candidate is null)
        {
            errors.Add(new("candidate", "Candidate plan is required."));
        }
        if (errors.Count != 0)
        {
            return CreationResult<CuttingPlan>.Failure(errors);
        }
        var names = new NameValidator();
        ValidateHeader(problem!, candidate!, names, errors, out var algorithmName, out var algorithmVersion);
        var demand = new Dictionary<string, RequiredPiece>(StringComparer.Ordinal);
        long totalDemanded = 0;
        foreach (var piece in problem!.Pieces)
        {
            demand[piece.LineId!] = piece;
            totalDemanded = checked(totalDemanded + piece.Quantity);
        }
        var validatedBars = new List<CuttingPlanBar>();
        var totals = ReplayBars(problem, candidate!, demand, totalDemanded, validatedBars, errors, out var seenInstances);
        if (candidate!.Bars is not null && seenInstances != totalDemanded)
        {
            errors.Add(new("candidate.bars", "Plan does not fulfill every demanded piece instance."));
        }
        if (candidate.ClaimedTotals is { } claimed && !TotalsMatch(totals, claimed))
        {
            errors.Add(new("candidate.claimedTotals", "Claimed plan totals do not match replayed cutting accounting."));
        }
        return errors.Count == 0
            ? CreationResult<CuttingPlan>.Success(new CuttingPlan(
                problem.Material, problem.Profile, problem.Settings, problem.Pieces,
                algorithmName!, algorithmVersion!, candidate.SolverTerminationReason,
                Array.AsReadOnly(validatedBars.ToArray()), totals))
            : CreationResult<CuttingPlan>.Failure(errors);
    }

    private static void ValidateHeader(
        CuttingProblem problem, CuttingPlanCandidate candidate, NameValidator names,
        List<ValidationError> errors, out string? algorithmName, out string? algorithmVersion)
    {
        if (!candidate.IsComplete)
        {
            errors.Add(new("candidate.isComplete", "Partial or incomplete plans cannot be accepted as feasible."));
        }
        if (candidate.OptimalityProven)
        {
            errors.Add(new("candidate.optimalityProven", "Optimality cannot be claimed."));
        }
        ValidateText(names, candidate.Material, "candidate.material", errors, problem.Material, "Plan material does not match the problem material.");
        ValidateText(names, candidate.Profile, "candidate.profile", errors, problem.Profile, "Plan profile does not match the problem profile.");
        var settingsErrors = CuttingSettingsValidation.Validate(candidate.Settings);
        errors.AddRange(settingsErrors);
        if (settingsErrors.Count == 0 && !SettingsMatch(problem.Settings, candidate.Settings!))
        {
            errors.Add(new("candidate.settings", "Plan settings do not match the problem settings."));
        }
        algorithmName = ValidateText(names, candidate.AlgorithmName, "candidate.algorithmName", errors);
        algorithmVersion = ValidateText(names, candidate.AlgorithmVersion, "candidate.algorithmVersion", errors);
        if (candidate.SolverTerminationReason is { } reason && !Enum.IsDefined(reason))
        {
            errors.Add(new("candidate.solverTerminationReason", "An established solver termination reason is required."));
        }
    }

    private static CuttingPlanTotals ReplayBars(
        CuttingProblem problem, CuttingPlanCandidate candidate, Dictionary<string, RequiredPiece> demand, long totalDemanded,
        List<CuttingPlanBar> validatedBars, List<ValidationError> errors, out long seenInstances)
    {
        seenInstances = 0;
        if (candidate.Bars is null)
        {
            errors.Add(new("candidate.bars", "Plan bars are required."));
            return new CuttingPlanTotals(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }
        var identifiers = new IdentifierValidator();
        var seenByLine = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        long piecesCount = 0, stock = 0, startTrim = 0, endTrim = 0, pieces = 0;
        long kerf = 0, remaining = 0, reusable = 0, scrap = 0, discarded = 0;
        long barIndex = 0;
        foreach (var candidateBar in candidate.Bars)
        {
            if (barIndex >= totalDemanded)
            {
                errors.Add(new($"candidate.bars[{barIndex}]", "Plan contains more bars than demanded piece instances."));
                break;
            }
            var barField = $"candidate.bars[{barIndex++}]";
            if (candidateBar is null)
            {
                errors.Add(new(barField, "A bar entry is required."));
            }
            else if (candidateBar.Placements is null)
            {
                errors.Add(new($"{barField}.placements", "Bar placements are required."));
            }
            else if (CuttingBar.Create(problem.Settings) is var barResult && !barResult.IsSuccess)
            {
                errors.AddRange(barResult.Errors);
            }
            else
            {
                var bar = barResult.Value!;
                var placed = ReplayBarPlacements(barField, candidateBar.Placements, demand, identifiers,
                    seenByLine, errors, ref bar, ref seenInstances, out var hadPlacements);
                if (!hadPlacements)
                {
                    errors.Add(new(barField, "Used bars must contain at least one placement."));
                }
                else if (bar.AccountedMaterialLength.InternalValue != bar.StockLength.InternalValue)
                {
                    errors.Add(new(barField, "Bar material balance does not equal stock length."));
                }
                else
                {
                    piecesCount = checked(piecesCount + bar.PieceCount);
                    stock = checked(stock + bar.StockLength.InternalValue);
                    startTrim = checked(startTrim + bar.StartTrim.InternalValue);
                    endTrim = checked(endTrim + bar.EndTrim.InternalValue);
                    pieces = checked(pieces + bar.PiecesLength.InternalValue);
                    kerf = checked(kerf + bar.AccountedKerf.InternalValue);
                    remaining = checked(remaining + bar.RemainingLength.InternalValue);
                    reusable = checked(reusable + bar.ReusableRemnantLength.InternalValue);
                    scrap = checked(scrap + bar.ScrapLength.InternalValue);
                    discarded = checked(discarded + bar.DiscardedLength.InternalValue);
                    validatedBars.Add(new CuttingPlanBar(validatedBars.Count, bar, placed));
                }
            }
        }
        return new CuttingPlanTotals(validatedBars.Count, piecesCount, stock, startTrim, endTrim,
            pieces, kerf, remaining, reusable, scrap, discarded);
    }

    private static IReadOnlyList<PlacedPiece> ReplayBarPlacements(
        string barField, IEnumerable<CandidatePlacement?> placements, Dictionary<string, RequiredPiece> demand,
        IdentifierValidator identifiers, Dictionary<string, HashSet<long>> seenByLine, List<ValidationError> errors,
        ref CuttingBar bar, ref long seenInstances, out bool hadPlacements)
    {
        var placed = new List<PlacedPiece>();
        var idx = 0;
        foreach (var placement in placements)
        {
            var field = $"{barField}.placements[{idx++}]";
            if (placement is null)
            {
                errors.Add(new(field, "A placement entry is required."));
            }
            else if (identifiers.Validate(placement.LineId, $"{field}.lineId") is var idResult && !idResult.IsSuccess)
            {
                errors.AddRange(idResult.Errors);
            }
            else if (!demand.TryGetValue(idResult.Value!, out var required))
            {
                errors.Add(new($"{field}.lineId", "Placement references an unknown demand line identifier."));
            }
            else if (placement.InstanceIndex < 0 || placement.InstanceIndex >= required.Quantity)
            {
                errors.Add(new($"{field}.instanceIndex", "Placement instance index is out of range for the demanded quantity."));
            }
            else if (!MarkSeen(seenByLine, required.LineId!, placement.InstanceIndex))
            {
                errors.Add(new($"{field}.instanceIndex", "Placement duplicates a demanded piece instance."));
            }
            else if (placement.Length.InternalValue != required.Length.InternalValue)
            {
                errors.Add(new($"{field}.length", "Placement length does not match the demanded piece length."));
            }
            else if (bar.EvaluatePlacement(required.Length) is var evalResult && !evalResult.IsSuccess)
            {
                errors.AddRange(evalResult.Errors);
            }
            else if (!evalResult.Value!.IsFeasible)
            {
                errors.Add(new(field, evalResult.Value.FailureReason == PlacementFailureReason.FullKerfDoesNotFit
                    ? "Piece does not fit with the required kerf."
                    : "Piece exceeds the remaining usable stock length."));
            }
            else
            {
                bar = evalResult.Value.ResultingBar!;
                seenInstances = checked(seenInstances + 1);
                placed.Add(new PlacedPiece(required.LineId!, placement.InstanceIndex, required.Length, evalResult.Value.AccountedKerf!.Value));
                continue;
            }
            break;
        }
        hadPlacements = idx > 0;
        return Array.AsReadOnly(placed.ToArray());
    }

    private static bool MarkSeen(Dictionary<string, HashSet<long>> seenByLine, string lineId, long instanceIndex)
    {
        if (!seenByLine.TryGetValue(lineId, out var seen))
        {
            seen = new HashSet<long>();
            seenByLine[lineId] = seen;
        }
        return seen.Add(instanceIndex);
    }

    private static string? ValidateText(
        NameValidator names, string? value, string field, List<ValidationError> errors,
        string? expected = null, string? mismatch = null)
    {
        var result = names.Validate(value, field);
        errors.AddRange(result.Errors);
        if (result.Value is not null && expected is not null && !string.Equals(result.Value, expected, StringComparison.Ordinal))
        {
            errors.Add(new(field, mismatch!));
        }
        return result.Value;
    }

    private static bool SettingsMatch(CuttingSettings a, CuttingSettings b)
    {
        return Equals(a.Unit, b.Unit)
            && a.StockLength.InternalValue == b.StockLength.InternalValue && a.BladeWidth.InternalValue == b.BladeWidth.InternalValue
            && a.KerfAccountingMode == b.KerfAccountingMode && a.MinimumReusableLength.InternalValue == b.MinimumReusableLength.InternalValue
            && a.StartTrim.InternalValue == b.StartTrim.InternalValue && a.EndTrim.InternalValue == b.EndTrim.InternalValue
            && a.BoundaryPolicy == b.BoundaryPolicy && a.Objective == b.Objective;
    }

    private static bool TotalsMatch(CuttingPlanTotals a, CuttingPlanTotals b)
    {
        return a.UsedBarCount == b.UsedBarCount && a.TotalPieceCount == b.TotalPieceCount && a.TotalStockInternalUnits == b.TotalStockInternalUnits
            && a.TotalStartTrimInternalUnits == b.TotalStartTrimInternalUnits && a.TotalEndTrimInternalUnits == b.TotalEndTrimInternalUnits
            && a.TotalPiecesInternalUnits == b.TotalPiecesInternalUnits && a.TotalAccountedKerfInternalUnits == b.TotalAccountedKerfInternalUnits
            && a.TotalRemainingInternalUnits == b.TotalRemainingInternalUnits && a.TotalReusableRemnantInternalUnits == b.TotalReusableRemnantInternalUnits
            && a.TotalScrapInternalUnits == b.TotalScrapInternalUnits && a.TotalDiscardedInternalUnits == b.TotalDiscardedInternalUnits;
    }
}
