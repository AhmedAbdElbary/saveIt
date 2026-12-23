using System.Globalization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Application.Settings;

/// <summary>Frozen camelCase field paths matching the v1 API and preview contracts.</summary>
public static class SettingsDraftFieldPaths
{
    public const string Settings = "settings";
    public const string Unit = "unit";
    public const string StockLength = "settings.stockLength";
    public const string BladeWidth = "settings.bladeWidth";
    public const string KerfAccountingMode = "settings.kerfAccountingMode";
    public const string ActualCutBoundaryPolicy = "settings.actualCutBoundaryPolicy";
    public const string StartTrim = "settings.startTrim";
    public const string EndTrim = "settings.endTrim";
    public const string MinReusableRemnant = "settings.minReusableRemnant";
    public const string Objective = "settings.objective";
    public const string RequestedCandidateEvaluations = "settings.requestedLimits.candidateEvaluations";
    public const string RequestedExecutionTime = "settings.requestedLimits.executionTime";
}

/// <summary>Single validation error attached to a canonical settings field path.</summary>
public sealed record SettingsDraftFieldError(string Field, string Message);

/// <summary>Raw unparsed string values held by the transient in-memory settings draft.</summary>
public sealed record SettingsDraftInput
{
    public string Unit { get; init; } = string.Empty;

    public string StockLength { get; init; } = string.Empty;

    public string BladeWidth { get; init; } = string.Empty;

    public string KerfAccountingMode { get; init; } = string.Empty;

    public string ActualCutBoundaryPolicy { get; init; } = string.Empty;

    public string StartTrim { get; init; } = string.Empty;

    public string EndTrim { get; init; } = string.Empty;

    public string MinReusableRemnant { get; init; } = string.Empty;

    public string Objective { get; init; } = string.Empty;

    public string RequestedCandidateEvaluations { get; init; } = string.Empty;

    public string RequestedExecutionTime { get; init; } = string.Empty;

    /// <summary>Creates the initial draft with only approved defaults prefilled and all required fields blank.</summary>
    public static SettingsDraftInput CreateInitial()
    {
        return new SettingsDraftInput
        {
            Unit = string.Empty,
            StockLength = string.Empty,
            BladeWidth = string.Empty,
            KerfAccountingMode = string.Empty,
            ActualCutBoundaryPolicy = nameof(Domain.Settings.ActualCutBoundaryPolicy.RequireFullKerf),
            StartTrim = "0",
            EndTrim = "0",
            MinReusableRemnant = string.Empty,
            Objective = nameof(OptimizationObjective.BarsThenWaste),
            RequestedCandidateEvaluations = string.Empty,
            RequestedExecutionTime = string.Empty
        };
    }

    /// <summary>Converts typed settings and optional requested limits into exact lossless draft text.</summary>
    public static SettingsDraftInput FromValidated(
        CuttingSettings settings,
        RequestedExecutionLimits? requestedLimits = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var unit = settings.Unit;
        var unitSymbol = unit?.Symbol ?? string.Empty;

        return new SettingsDraftInput
        {
            Unit = unitSymbol,
            StockLength = FormatLength(settings.StockLength, unit),
            BladeWidth = FormatLength(settings.BladeWidth, unit),
            KerfAccountingMode = settings.KerfAccountingMode.ToString(),
            ActualCutBoundaryPolicy = settings.BoundaryPolicy.ToString(),
            StartTrim = FormatLength(settings.StartTrim, unit),
            EndTrim = FormatLength(settings.EndTrim, unit),
            MinReusableRemnant = FormatLength(settings.MinimumReusableLength, unit),
            Objective = settings.Objective.ToString(),
            RequestedCandidateEvaluations = requestedLimits is null
                ? string.Empty
                : requestedLimits.CandidateEvaluations.ToString(CultureInfo.InvariantCulture),
            RequestedExecutionTime = requestedLimits is null
                ? string.Empty
                : requestedLimits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture)
        };
    }

    private static string FormatLength(Length length, LengthUnit? unit)
    {
        if (length.InternalValue == 0)
        {
            return "0";
        }

        if (unit is null)
        {
            return string.Empty;
        }

        var withDisplayUnit = LengthOperations.WithDisplayUnit(length, unit);
        return LengthOperations.Format(withDisplayUnit);
    }
}

/// <summary>Validated typed settings and resolved execution limits produced from a valid draft.</summary>
public sealed record ValidatedSettingsDraft(
    LengthUnit Unit,
    CuttingSettings Settings,
    RequestedExecutionLimits? RequestedLimits,
    EffectiveExecutionLimits EffectiveLimits,
    Length UsableLength);

/// <summary>Immutable snapshot of the transient in-memory settings draft state and validation outcome.</summary>
public sealed record SettingsDraftSnapshot(
    long InputRevision,
    SettingsDraftInput Values,
    ServerLimits ServerLimits,
    PreviewSettingKey? ActiveSetting,
    ValidatedSettingsDraft? ValidatedDraft,
    IReadOnlyList<SettingsDraftFieldError> Errors)
{
    /// <summary>Whether every required field, policy rule, trim sum, and optional limit is currently valid.</summary>
    public bool IsValid
    {
        get
        {
            return ValidatedDraft is not null && Errors.Count == 0;
        }
    }

    /// <summary>Returns cross-field errors attached to the root <c>settings</c> path.</summary>
    public IReadOnlyList<SettingsDraftFieldError> CrossFieldErrors
    {
        get
        {
            var matches = new List<SettingsDraftFieldError>();
            foreach (var error in Errors)
            {
                if (string.Equals(error.Field, SettingsDraftFieldPaths.Settings, StringComparison.Ordinal))
                {
                    matches.Add(error);
                }
            }

            return matches;
        }
    }

    /// <summary>Returns whether any error is attached to the specified field path.</summary>
    public bool HasError(string fieldPath)
    {
        foreach (var error in Errors)
        {
            if (string.Equals(error.Field, fieldPath, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns the joined error text for the specified field path, or <c>null</c> when valid.</summary>
    public string? GetFieldError(string fieldPath)
    {
        List<string>? messages = null;
        foreach (var error in Errors)
        {
            if (!string.Equals(error.Field, fieldPath, StringComparison.Ordinal))
            {
                continue;
            }

            messages ??= [];
            messages.Add(error.Message);
        }

        if (messages is null)
        {
            return null;
        }

        return string.Join(" ", messages);
    }
}
