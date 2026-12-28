using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Domain.Settings;

internal static class CuttingSettingsValidation
{
    public static IReadOnlyList<ValidationError> Validate(CuttingSettings? settings)
    {
        var errors = new List<ValidationError>();
        if (settings is null)
        {
            errors.Add(new("settings", "Settings are required."));
            return errors;
        }

        if (settings.Unit is null)
        {
            errors.Add(new("settings.unit", "An explicit length unit is required."));
        }

        var validStock = ValidateLength(settings.StockLength, "settings.stockLength", positive: true, errors);
        ValidateLength(settings.BladeWidth, "settings.bladeWidth", positive: false, errors);
        ValidateLength(settings.MinimumReusableLength, "settings.minimumReusableLength", positive: false, errors);
        var validStart = ValidateLength(settings.StartTrim, "settings.startTrim", positive: false, errors);
        var validEnd = ValidateLength(settings.EndTrim, "settings.endTrim", positive: false, errors);
        if (validStock && validStart && validEnd &&
            checked(settings.StartTrim.InternalValue + settings.EndTrim.InternalValue) > settings.StockLength.InternalValue)
        {
            errors.Add(new("settings", "Combined trims must not exceed stock length."));
        }

        if (!Enum.IsDefined(settings.KerfAccountingMode))
        {
            errors.Add(new("settings.kerfAccountingMode", "An established kerf accounting mode is required."));
        }

        if (!Enum.IsDefined(settings.BoundaryPolicy))
        {
            errors.Add(new("settings.boundaryPolicy", "An established boundary policy is required."));
        }

        if (!Enum.IsDefined(settings.Objective))
        {
            errors.Add(new("settings.objective", "An established optimization objective is required."));
        }

        if (settings.KerfAccountingMode == KerfAccountingMode.ConservativePerPiece &&
            settings.BoundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd)
        {
            errors.Add(new("settings.boundaryPolicy", "Partial kerf is incompatible with conservative accounting."));
        }

        return errors;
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
