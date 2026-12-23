using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Configuration;

/// <summary>Validates portable settings snapshots and maps Domain notifications to v1 portable contract paths and codes.</summary>
public static class PortableSettingsValidator
{
    /// <summary>
    /// Validates a snapshot for canonical export. Physical rules and positivity of optional requested limits are always
    /// enforced; trusted server ceilings are checked only when <paramref name="serverLimits"/> is explicitly provided.
    /// </summary>
    public static IReadOnlyList<SettingsFileError> ValidateForExport(
        PortableSettingsSnapshot? snapshot,
        ServerLimits? serverLimits = null)
    {
        var errors = new List<SettingsFileError>();
        if (snapshot is null)
        {
            errors.Add(new SettingsFileError(string.Empty, PortableSettingsErrorCodes.Required, "Portable settings snapshot is required."));
            return errors;
        }

        ValidateSettings(snapshot.Settings, errors);
        ValidateRequestedLimits(snapshot.RequestedLimits, serverLimits, errors);
        return errors;
    }

    /// <summary>Validates Domain physical and policy rules by reusing <see cref="CuttingBar.Create"/>.</summary>
    public static void ValidateSettings(CuttingSettings? settings, List<SettingsFileError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var result = CuttingBar.Create(settings);
        if (result.IsSuccess)
        {
            return;
        }

        foreach (var error in result.Errors)
        {
            errors.Add(NormalizeDomainError(error));
        }
    }

    /// <summary>
    /// Validates optional requested execution budgets without clamping.
    /// When <paramref name="serverLimits"/> is non-null, ceilings are enforced via <see cref="EffectiveExecutionLimits.Create"/>.
    /// </summary>
    public static void ValidateRequestedLimits(
        RequestedExecutionLimits? requestedLimits,
        ServerLimits? serverLimits,
        List<SettingsFileError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (requestedLimits is null)
        {
            return;
        }

        var hasInvalidEvaluations = requestedLimits.CandidateEvaluations <= 0;
        var hasInvalidTime = requestedLimits.ExecutionTime <= TimeSpan.Zero;
        if (hasInvalidEvaluations)
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.candidateEvaluations",
                PortableSettingsErrorCodes.OutOfRange,
                "Candidate evaluations must be positive."));
        }

        if (hasInvalidTime)
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.executionTime",
                PortableSettingsErrorCodes.OutOfRange,
                "Execution time must be positive."));
        }

        if (serverLimits is null)
        {
            return;
        }

        var effective = EffectiveExecutionLimits.Create(requestedLimits, serverLimits);
        if (effective.IsSuccess)
        {
            return;
        }

        foreach (var error in effective.Errors)
        {
            if ((hasInvalidEvaluations && error.Field == "requestedLimits.candidateEvaluations")
                || (hasInvalidTime && error.Field == "requestedLimits.executionTime"))
            {
                continue;
            }

            errors.Add(NormalizeDomainError(error));
        }
    }

    /// <summary>Maps a Domain validation notification to the flat v1 portable settings field path and error code.</summary>
    public static SettingsFileError NormalizeDomainError(ValidationError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var field = MapFieldName(error.Field);
        var code = MapErrorCode(error.Field, error.Reason);
        return new SettingsFileError(field, code, error.Reason);
    }

    private static string MapFieldName(string domainField)
    {
        return domainField switch
        {
            "settings" => string.Empty,
            "settings.unit" => "unit",
            "settings.stockLength" => "stockLength",
            "settings.bladeWidth" => "bladeWidth",
            "settings.kerfAccountingMode" => "kerfAccountingMode",
            "settings.boundaryPolicy" => "actualCutBoundaryPolicy",
            "settings.startTrim" => "startTrim",
            "settings.endTrim" => "endTrim",
            "settings.minimumReusableLength" => "minReusableRemnant",
            "settings.objective" => "objective",
            _ => domainField
        };
    }

    private static string MapErrorCode(string domainField, string reason)
    {
        if (reason.Contains("incompatible", StringComparison.OrdinalIgnoreCase))
        {
            return PortableSettingsErrorCodes.IncompatiblePolicy;
        }

        if (domainField is "settings.kerfAccountingMode" or "settings.boundaryPolicy" or "settings.objective")
        {
            return PortableSettingsErrorCodes.UnsupportedEnumValue;
        }

        if (domainField.StartsWith("requestedLimits.", StringComparison.Ordinal)
            && (reason.Contains("between 1 and", StringComparison.OrdinalIgnoreCase)
                || reason.Contains("at most", StringComparison.OrdinalIgnoreCase)))
        {
            return PortableSettingsErrorCodes.LimitExceeded;
        }

        if (reason.Contains("required", StringComparison.OrdinalIgnoreCase))
        {
            return PortableSettingsErrorCodes.Required;
        }

        if (reason.Contains("combined trims", StringComparison.OrdinalIgnoreCase)
            || reason.Contains("positive", StringComparison.OrdinalIgnoreCase)
            || reason.Contains("range", StringComparison.OrdinalIgnoreCase))
        {
            return PortableSettingsErrorCodes.OutOfRange;
        }

        return PortableSettingsErrorCodes.InvalidFormat;
    }
}
