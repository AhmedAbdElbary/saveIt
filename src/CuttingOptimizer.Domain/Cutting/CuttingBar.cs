using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Immutable accounting state for one standard stock bar and its sequential placements.</summary>
public sealed class CuttingBar
{
    private CuttingBar(
        CuttingSettings settings,
        long usableLength,
        long piecesLength,
        long accountedKerf,
        long remainingLength,
        long pieceCount)
    {
        Settings = settings;
        UsableLength = ToLength(usableLength, settings);
        PiecesLength = ToLength(piecesLength, settings);
        AccountedKerf = ToLength(accountedKerf, settings);
        RemainingLength = ToLength(remainingLength, settings);
        PieceCount = pieceCount;
    }

    /// <summary>The validated settings governing this bar.</summary>
    public CuttingSettings Settings { get; }

    /// <summary>Original stock length before trim allowances.</summary>
    public Length StockLength => Settings.StockLength;

    /// <summary>Material removed by the start trim allowance.</summary>
    public Length StartTrim => Settings.StartTrim;

    /// <summary>Material removed by the end trim allowance.</summary>
    public Length EndTrim => Settings.EndTrim;

    /// <summary>Stock length remaining after both trims.</summary>
    public Length UsableLength { get; }

    /// <summary>Total length of successfully placed pieces.</summary>
    public Length PiecesLength { get; }

    /// <summary>Total stock material consumed by separating cuts.</summary>
    public Length AccountedKerf { get; }

    /// <summary>Unallocated usable stock after the successful placements.</summary>
    public Length RemainingLength { get; }

    /// <summary>Number of successfully placed pieces.</summary>
    public long PieceCount { get; }

    /// <summary>Whether this bar contains at least one piece.</summary>
    public bool IsUsed => PieceCount > 0;

    /// <summary>Positive final remainder classified as reusable; zero when unused or not reusable.</summary>
    public Length ReusableRemnantLength => IsUsed && RemainingLength.InternalValue > 0 &&
        RemainingLength.InternalValue >= Settings.MinimumReusableLength.InternalValue
            ? RemainingLength
            : ToLength(0, Settings);

    /// <summary>Positive final remainder classified as scrap; zero when unused or reusable.</summary>
    public Length ScrapLength => IsUsed && RemainingLength.InternalValue > 0 &&
        RemainingLength.InternalValue < Settings.MinimumReusableLength.InternalValue
            ? RemainingLength
            : ToLength(0, Settings);

    /// <summary>Trims, accounted kerf, and scrap for this used bar; zero when the bar is unused.</summary>
    public Length DiscardedLength => IsUsed
        ? ToLength(checked(StartTrim.InternalValue + EndTrim.InternalValue +
                           AccountedKerf.InternalValue + ScrapLength.InternalValue), Settings)
        : ToLength(0, Settings);

    /// <summary>All stock material represented by trims, pieces, kerf, and the final remainder.</summary>
    public Length AccountedMaterialLength => ToLength(
        checked(StartTrim.InternalValue + EndTrim.InternalValue + PiecesLength.InternalValue +
                AccountedKerf.InternalValue + RemainingLength.InternalValue),
        Settings);

    /// <summary>Validates settings and creates an empty bar with both trims deducted once.</summary>
    public static CreationResult<CuttingBar> Create(CuttingSettings? settings)
    {
        var errors = CuttingSettingsValidation.Validate(settings);
        if (errors.Count != 0)
        {
            return CreationResult<CuttingBar>.Failure(errors);
        }

        var validatedSettings = settings!;
        var usableLength = checked(validatedSettings.StockLength.InternalValue -
                                   validatedSettings.StartTrim.InternalValue -
                                   validatedSettings.EndTrim.InternalValue);
        return CreationResult<CuttingBar>.Success(new CuttingBar(
            validatedSettings, usableLength, 0, 0, usableLength, 0));
    }

    /// <summary>
    /// Evaluates a piece against the current remainder. A valid but infeasible placement is a successful
    /// evaluation with a failure reason; invalid piece lengths return validation errors.
    /// </summary>
    public CreationResult<PlacementEvaluation> EvaluatePlacement(Length pieceLength)
    {
        if (pieceLength.InternalValue <= 0 ||
            pieceLength.InternalValue > LengthOperations.MaxInternalUnits)
        {
            return CreationResult<PlacementEvaluation>.Failure(
                [new ValidationError("pieceLength", "Piece length must be positive and within the supported range.")]);
        }

        var remaining = RemainingLength.InternalValue;
        var piece = pieceLength.InternalValue;
        if (piece > remaining)
        {
            return CreationResult<PlacementEvaluation>.Success(
                PlacementEvaluation.DoesNotFit(PlacementFailureReason.PieceExceedsRemaining));
        }

        var exactActualFit = Settings.KerfAccountingMode == KerfAccountingMode.ActualCut &&
                             piece == remaining;
        long consumedKerf;
        if (exactActualFit)
        {
            consumedKerf = 0;
        }
        else if (Settings.KerfAccountingMode == KerfAccountingMode.ConservativePerPiece ||
                 Settings.BoundaryPolicy == ActualCutBoundaryPolicy.RequireFullKerf)
        {
            var availableKerf = remaining - piece;
            if (Settings.BladeWidth.InternalValue > availableKerf)
            {
                return CreationResult<PlacementEvaluation>.Success(
                    PlacementEvaluation.DoesNotFit(PlacementFailureReason.FullKerfDoesNotFit));
            }

            consumedKerf = Settings.BladeWidth.InternalValue;
        }
        else
        {
            consumedKerf = Math.Min(Settings.BladeWidth.InternalValue, remaining - piece);
        }

        var nextRemaining = checked(remaining - piece - consumedKerf);
        var nextBar = new CuttingBar(
            Settings,
            UsableLength.InternalValue,
            checked(PiecesLength.InternalValue + piece),
            checked(AccountedKerf.InternalValue + consumedKerf),
            nextRemaining,
            checked(PieceCount + 1));
        return CreationResult<PlacementEvaluation>.Success(
            PlacementEvaluation.Placed(nextBar, ToLength(consumedKerf, Settings)));
    }

    /// <summary>Preflight helper for one piece against a fresh bar using the same placement rules.</summary>
    public static CreationResult<PlacementEvaluation> EvaluateFreshBar(
        CuttingSettings? settings,
        Length pieceLength)
    {
        var barResult = Create(settings);
        if (!barResult.IsSuccess)
        {
            return CreationResult<PlacementEvaluation>.Failure(barResult.Errors);
        }

        return barResult.Value!.EvaluatePlacement(pieceLength);
    }

    private static Length ToLength(long value, CuttingSettings settings) =>
        LengthOperations.FromInternalUnits(value, settings.Unit!, allowZero: true);
}
