using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Validates structural input without running optimization or creating jobs or usage records.</summary>
public static class CuttingProblemFactory
{
    /// <summary>Normalizes names and snapshots bounded demand; success does not guarantee any piece fits stock.</summary>
    public static CreationResult<CuttingProblem> Create(
        string? material,
        string? profile,
        CuttingSettings? settings,
        IEnumerable<RequiredPiece?>? pieces,
        DemandLimits? limits = null)
    {
        limits ??= DemandLimits.Default;
        var errors = new List<ValidationError>();
        var names = new NameValidator();
        var materialResult = names.Validate(material, "material");
        var profileResult = names.Validate(profile, "profile");
        errors.AddRange(materialResult.Errors);
        errors.AddRange(profileResult.Errors);
        errors.AddRange(CuttingSettingsValidation.Validate(settings));

        var snapshot = new List<RequiredPiece>();
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var identifierValidator = new IdentifierValidator();
        long expandedCount = 0;
        if (pieces is null)
        {
            errors.Add(new("demand", "Demand is required."));
        }
        else
        {
            var rowCount = 0;
            foreach (var piece in pieces)
            {
                if (rowCount == limits.MaximumDemandRows)
                {
                    errors.Add(new("demand", $"Demand must not exceed {limits.MaximumDemandRows} rows."));
                    break;
                }

                rowCount++;
                var field = $"demand[{rowCount - 1}]";
                if (piece is null)
                {
                    errors.Add(new(field, "A demand row is required."));
                    continue;
                }

                snapshot.Add(piece);
                var idResult = identifierValidator.Validate(piece.LineId, $"{field}.lineId");
                errors.AddRange(idResult.Errors);
                if (idResult.Value is { } id && !identifiers.Add(id))
                {
                    errors.Add(new($"{field}.lineId", "Line identifiers must be unique using ordinal comparison."));
                }

                ValidateLength(piece.Length, $"{field}.length", positive: true, errors);
                // Compare against remaining capacity before adding, so even extreme quantities cannot overflow.
                if (piece.Quantity <= 0)
                {
                    errors.Add(new($"{field}.quantity", "Quantity must be positive."));
                }
                else if (piece.Quantity > limits.MaximumExpandedPieces - expandedCount)
                {
                    errors.Add(new($"{field}.quantity", $"Expanded demand must not exceed {limits.MaximumExpandedPieces} pieces."));
                }
                else
                {
                    expandedCount = checked(expandedCount + piece.Quantity);
                }
            }

            if (rowCount == 0)
            {
                errors.Add(new("demand", "At least one demand row is required."));
            }
        }

        return errors.Count == 0
            ? CreationResult<CuttingProblem>.Success(new CuttingProblem(
                materialResult.Value!, profileResult.Value!, settings!, snapshot))
            : CreationResult<CuttingProblem>.Failure(errors);
    }

    private static bool ValidateLength(Length length, string field, bool positive, List<ValidationError> errors)
    {
        if (length.InternalValue < (positive ? 1 : 0) || length.InternalValue > LengthOperations.MaxInternalUnits)
        {
            errors.Add(new(field, positive
                ? "Length must be positive and within the supported range."
                : "Length must be nonnegative and within the supported range."));
            return false;
        }

        return true;
    }
}
