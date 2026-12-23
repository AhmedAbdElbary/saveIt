using System.Globalization;
using System.Text.RegularExpressions;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Preview;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Settings;

/// <summary>
/// Manages a transient in-memory 1D cutting settings draft with lossless metric unit switching,
/// Domain rule validation, server-ceiling enforcement, monotonic input revisions, and change hooks.
/// </summary>
public sealed partial class SettingsDraftController
{
    private static readonly Regex ExecutionTimePattern = CreateExecutionTimePattern();

    private SettingsDraftInput _values;
    private PreviewSettingKey? _activeSetting;
    private long _inputRevision;
    private SettingsDraftSnapshot _current;
    private LengthUnit? _stockLengthUnit;
    private LengthUnit? _bladeWidthUnit;
    private LengthUnit? _minReusableRemnantUnit;
    private LengthUnit? _startTrimUnit;
    private LengthUnit? _endTrimUnit;

    /// <summary>Initializes a new draft controller bounded by the supplied immutable server ceilings.</summary>
    public SettingsDraftController(ServerLimits? serverLimits = null)
    {
        ServerLimits = serverLimits ?? ServerLimits.Default;
        _values = SettingsDraftInput.CreateInitial();
        _activeSetting = null;
        _inputRevision = 0;
        _current = BuildSnapshot(_inputRevision, _values, _activeSetting);
    }

    /// <summary>Raised whenever draft values or validation state change with a new input revision.</summary>
    public event Action<SettingsDraftSnapshot>? Changed;

    /// <summary>Raised whenever the focused/active configuration setting changes.</summary>
    public event Action<PreviewSettingKey?>? ActiveSettingChanged;

    /// <summary>Trusted server execution ceilings applied to optional requested limits.</summary>
    public ServerLimits ServerLimits { get; }

    /// <summary>Current immutable draft snapshot including validation errors and typed result.</summary>
    public SettingsDraftSnapshot Current
    {
        get
        {
            return _current;
        }
    }

    /// <summary>Monotonic revision incremented on each draft value, unit, apply, or reset mutation.</summary>
    public long InputRevision
    {
        get
        {
            return _inputRevision;
        }
    }

    /// <summary>Currently focused setting key for contextual preview coordination.</summary>
    public PreviewSettingKey? ActiveSetting
    {
        get
        {
            return _activeSetting;
        }
    }

    /// <summary>Whether the current draft represents valid settings and execution limits.</summary>
    public bool IsValid
    {
        get
        {
            return _current.IsValid;
        }
    }

    /// <summary>Typed validated settings and effective limits when valid; otherwise <c>null</c>.</summary>
    public ValidatedSettingsDraft? ValidatedDraft
    {
        get
        {
            return _current.ValidatedDraft;
        }
    }

    /// <summary>
    /// Updates the display unit. When switching between valid units, parseable length values are
    /// converted losslessly to preserve physical internal values; unparseable raw text is preserved verbatim.
    /// </summary>
    public SettingsDraftSnapshot SetUnit(string? unitText)
    {
        var nextRaw = Normalize(unitText);
        if (string.Equals(_values.Unit, nextRaw, StringComparison.Ordinal))
        {
            return _current;
        }

        var nextUnit = TryParseUnit(nextRaw);
        if (nextUnit is null)
        {
            // Preserve per-field source units when unit is cleared or invalid so a subsequent
            // valid unit selection still converts untouched length values losslessly.
            return CommitValues(_values with { Unit = nextRaw });
        }

        var nextValues = _values with
        {
            Unit = nextRaw,
            StockLength = ConvertLengthIfPossible(_values.StockLength, _stockLengthUnit, nextUnit, allowZero: false),
            BladeWidth = ConvertLengthIfPossible(_values.BladeWidth, _bladeWidthUnit, nextUnit, allowZero: true),
            MinReusableRemnant = ConvertLengthIfPossible(_values.MinReusableRemnant, _minReusableRemnantUnit, nextUnit, allowZero: true),
            StartTrim = ConvertLengthIfPossible(_values.StartTrim, _startTrimUnit, nextUnit, allowZero: true),
            EndTrim = ConvertLengthIfPossible(_values.EndTrim, _endTrimUnit, nextUnit, allowZero: true)
        };

        SetAllLengthSourceUnits(nextUnit);
        return CommitValues(nextValues);
    }

    /// <summary>Updates the raw stock length input text.</summary>
    public SettingsDraftSnapshot SetStockLength(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.StockLength, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _stockLengthUnit = TryParseUnit(_values.Unit);
        return CommitValues(_values with { StockLength = next });
    }

    /// <summary>Updates the raw blade width input text.</summary>
    public SettingsDraftSnapshot SetBladeWidth(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.BladeWidth, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _bladeWidthUnit = TryParseUnit(_values.Unit);
        return CommitValues(_values with { BladeWidth = next });
    }

    /// <summary>Updates the kerf accounting mode without silently altering the boundary policy.</summary>
    public SettingsDraftSnapshot SetKerfAccountingMode(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.KerfAccountingMode, next, StringComparison.Ordinal))
        {
            return _current;
        }

        return CommitValues(_values with { KerfAccountingMode = next });
    }

    /// <summary>Updates the actual-cut boundary policy without silently altering the kerf accounting mode.</summary>
    public SettingsDraftSnapshot SetActualCutBoundaryPolicy(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.ActualCutBoundaryPolicy, next, StringComparison.Ordinal))
        {
            return _current;
        }

        return CommitValues(_values with { ActualCutBoundaryPolicy = next });
    }

    /// <summary>Updates the raw start trim allowance input text.</summary>
    public SettingsDraftSnapshot SetStartTrim(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.StartTrim, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _startTrimUnit = TryParseUnit(_values.Unit);
        return CommitValues(_values with { StartTrim = next });
    }

    /// <summary>Updates the raw end trim allowance input text.</summary>
    public SettingsDraftSnapshot SetEndTrim(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.EndTrim, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _endTrimUnit = TryParseUnit(_values.Unit);
        return CommitValues(_values with { EndTrim = next });
    }

    /// <summary>Updates the raw minimum reusable remnant threshold input text.</summary>
    public SettingsDraftSnapshot SetMinReusableRemnant(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.MinReusableRemnant, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _minReusableRemnantUnit = TryParseUnit(_values.Unit);
        return CommitValues(_values with { MinReusableRemnant = next });
    }

    /// <summary>Updates the optimization objective selection.</summary>
    public SettingsDraftSnapshot SetObjective(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.Objective, next, StringComparison.Ordinal))
        {
            return _current;
        }

        return CommitValues(_values with { Objective = next });
    }

    /// <summary>Updates the optional requested candidate evaluations budget text.</summary>
    public SettingsDraftSnapshot SetRequestedCandidateEvaluations(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.RequestedCandidateEvaluations, next, StringComparison.Ordinal))
        {
            return _current;
        }

        return CommitValues(_values with { RequestedCandidateEvaluations = next });
    }

    /// <summary>Updates the optional requested execution time budget text.</summary>
    public SettingsDraftSnapshot SetRequestedExecutionTime(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_values.RequestedExecutionTime, next, StringComparison.Ordinal))
        {
            return _current;
        }

        return CommitValues(_values with { RequestedExecutionTime = next });
    }

    /// <summary>Updates the active setting key without incrementing the input revision.</summary>
    public void SetActiveSetting(PreviewSettingKey? settingKey)
    {
        if (_activeSetting == settingKey)
        {
            return;
        }

        _activeSetting = settingKey;
        _current = _current with { ActiveSetting = _activeSetting };
        ActiveSettingChanged?.Invoke(_activeSetting);
    }

    /// <summary>Replaces all draft inputs verbatim without substituting silent defaults for invalid values.</summary>
    public SettingsDraftSnapshot ApplyDraft(SettingsDraftInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var normalized = new SettingsDraftInput
        {
            Unit = Normalize(input.Unit),
            StockLength = Normalize(input.StockLength),
            BladeWidth = Normalize(input.BladeWidth),
            KerfAccountingMode = Normalize(input.KerfAccountingMode),
            ActualCutBoundaryPolicy = Normalize(input.ActualCutBoundaryPolicy),
            StartTrim = Normalize(input.StartTrim),
            EndTrim = Normalize(input.EndTrim),
            MinReusableRemnant = Normalize(input.MinReusableRemnant),
            Objective = Normalize(input.Objective),
            RequestedCandidateEvaluations = Normalize(input.RequestedCandidateEvaluations),
            RequestedExecutionTime = Normalize(input.RequestedExecutionTime)
        };

        SetAllLengthSourceUnits(TryParseUnit(normalized.Unit));
        return CommitValues(normalized);
    }

    /// <summary>Applies typed settings and optional requested limits as exact lossless draft text.</summary>
    public SettingsDraftSnapshot ApplyValidated(
        CuttingSettings settings,
        RequestedExecutionLimits? requestedLimits = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ApplyDraft(SettingsDraftInput.FromValidated(settings, requestedLimits));
    }

    /// <summary>Resets the draft to approved defaults only with all required fields blank.</summary>
    public SettingsDraftSnapshot Reset()
    {
        var activeChanged = _activeSetting is not null;
        _activeSetting = null;
        SetAllLengthSourceUnits(null);
        var snapshot = CommitValues(SettingsDraftInput.CreateInitial());
        if (activeChanged)
        {
            ActiveSettingChanged?.Invoke(null);
        }

        return snapshot;
    }

    [GeneratedRegex(@"^(?:[0-9]+\.)?[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?$", RegexOptions.CultureInvariant)]
    private static partial Regex CreateExecutionTimePattern();

    private static string Normalize(string? value)
    {
        return value ?? string.Empty;
    }

    private static LengthUnit? TryParseUnit(string raw)
    {
        if (string.Equals(raw, LengthUnit.Millimeter.Symbol, StringComparison.Ordinal))
        {
            return LengthUnit.Millimeter;
        }

        if (string.Equals(raw, LengthUnit.Centimeter.Symbol, StringComparison.Ordinal))
        {
            return LengthUnit.Centimeter;
        }

        if (string.Equals(raw, LengthUnit.Meter.Symbol, StringComparison.Ordinal))
        {
            return LengthUnit.Meter;
        }

        return null;
    }

    private void SetAllLengthSourceUnits(LengthUnit? unit)
    {
        _stockLengthUnit = unit;
        _bladeWidthUnit = unit;
        _minReusableRemnantUnit = unit;
        _startTrimUnit = unit;
        _endTrimUnit = unit;
    }

    private static string ConvertLengthIfPossible(
        string raw,
        LengthUnit? previousUnit,
        LengthUnit? nextUnit,
        bool allowZero)
    {
        if (raw.Length == 0 || previousUnit is null || nextUnit is null || previousUnit == nextUnit)
        {
            return raw;
        }

        try
        {
            var parsed = LengthOperations.Parse(raw, previousUnit, allowZero);
            var converted = LengthOperations.WithDisplayUnit(parsed, nextUnit);
            return LengthOperations.Format(converted);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return raw;
        }
    }

    private SettingsDraftSnapshot CommitValues(SettingsDraftInput nextValues)
    {
        _values = nextValues;
        _inputRevision++;
        _current = BuildSnapshot(_inputRevision, _values, _activeSetting);
        Changed?.Invoke(_current);
        return _current;
    }

    private SettingsDraftSnapshot BuildSnapshot(
        long revision,
        SettingsDraftInput values,
        PreviewSettingKey? activeSetting)
    {
        var errors = new List<SettingsDraftFieldError>();

        var unit = ParseUnit(values.Unit, errors);
        var stockOk = TryParseLength(values.StockLength, unit, allowZero: false, SettingsDraftFieldPaths.StockLength, errors, out var stockLength);
        var bladeOk = TryParseLength(values.BladeWidth, unit, allowZero: true, SettingsDraftFieldPaths.BladeWidth, errors, out var bladeWidth);
        var remnantOk = TryParseLength(values.MinReusableRemnant, unit, allowZero: true, SettingsDraftFieldPaths.MinReusableRemnant, errors, out var minReusableRemnant);
        var startTrimOk = TryParseLength(values.StartTrim, unit, allowZero: true, SettingsDraftFieldPaths.StartTrim, errors, out var startTrim);
        var endTrimOk = TryParseLength(values.EndTrim, unit, allowZero: true, SettingsDraftFieldPaths.EndTrim, errors, out var endTrim);

        var kerfModeOk = TryParseEnum(values.KerfAccountingMode, SettingsDraftFieldPaths.KerfAccountingMode, errors, out KerfAccountingMode kerfMode);
        var boundaryOk = TryParseEnum(values.ActualCutBoundaryPolicy, SettingsDraftFieldPaths.ActualCutBoundaryPolicy, errors, out ActualCutBoundaryPolicy boundaryPolicy);
        var objectiveOk = TryParseEnum(values.Objective, SettingsDraftFieldPaths.Objective, errors, out OptimizationObjective objective);

        CuttingSettings? settings = null;
        Length usableLength = default;
        var domainValidated = false;

        if (unit is not null && stockOk && bladeOk && remnantOk && startTrimOk && endTrimOk && kerfModeOk && boundaryOk && objectiveOk)
        {
            var candidate = new CuttingSettings(
                unit,
                stockLength,
                bladeWidth,
                kerfMode,
                minReusableRemnant,
                startTrim,
                endTrim,
                boundaryPolicy,
                objective);

            var barResult = CuttingBar.Create(candidate);
            if (barResult.IsSuccess && barResult.Value is not null)
            {
                settings = candidate;
                usableLength = barResult.Value.UsableLength;
                domainValidated = true;
            }
            else
            {
                foreach (var domainError in barResult.Errors)
                {
                    errors.Add(MapDomainError(domainError));
                }
            }
        }
        else if (kerfModeOk && boundaryOk
            && kerfMode == KerfAccountingMode.ConservativePerPiece
            && boundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd)
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.ActualCutBoundaryPolicy,
                "Partial kerf is incompatible with conservative accounting."));
        }

        var effectiveLimits = ValidateLimits(
            values.RequestedCandidateEvaluations,
            values.RequestedExecutionTime,
            errors,
            out var requestedLimits);

        ValidatedSettingsDraft? validated = null;
        if (errors.Count == 0 && domainValidated && unit is not null && settings is not null && effectiveLimits is not null)
        {
            validated = new ValidatedSettingsDraft(unit, settings, requestedLimits, effectiveLimits, usableLength);
        }

        return new SettingsDraftSnapshot(
            revision,
            values,
            ServerLimits,
            activeSetting,
            validated,
            errors.AsReadOnly());
    }

    private static LengthUnit? ParseUnit(string raw, List<SettingsDraftFieldError> errors)
    {
        if (raw.Length == 0)
        {
            errors.Add(new SettingsDraftFieldError(SettingsDraftFieldPaths.Unit, "Select a length unit."));
            return null;
        }

        var parsed = TryParseUnit(raw);
        if (parsed is not null)
        {
            return parsed;
        }

        errors.Add(new SettingsDraftFieldError(
            SettingsDraftFieldPaths.Unit,
            "Length unit must be 'mm', 'cm', or 'm'."));
        return null;
    }

    private static bool TryParseLength(
        string raw,
        LengthUnit? unit,
        bool allowZero,
        string fieldPath,
        List<SettingsDraftFieldError> errors,
        out Length value)
    {
        value = default;
        if (raw.Length == 0)
        {
            errors.Add(new SettingsDraftFieldError(fieldPath, "This value is required."));
            return false;
        }

        if (unit is null)
        {
            return false;
        }

        try
        {
            value = LengthOperations.Parse(raw, unit, allowZero);
            return true;
        }
        catch (FormatException ex)
        {
            errors.Add(new SettingsDraftFieldError(fieldPath, ex.Message));
            return false;
        }
        catch (OverflowException)
        {
            errors.Add(new SettingsDraftFieldError(fieldPath, "Value exceeds the supported numeric range."));
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            errors.Add(new SettingsDraftFieldError(
                fieldPath,
                allowZero
                    ? "Length must be between 0 and 10 km inclusive."
                    : "Length must be greater than 0 and at most 10 km."));
            return false;
        }
    }

    private static bool TryParseEnum<TEnum>(
        string raw,
        string fieldPath,
        List<SettingsDraftFieldError> errors,
        out TEnum value)
        where TEnum : struct, Enum
    {
        value = default;
        if (raw.Length == 0)
        {
            errors.Add(new SettingsDraftFieldError(fieldPath, "This selection is required."));
            return false;
        }

        if (raw[0] is >= '0' and <= '9' or '-' or '+'
            || !Enum.TryParse(raw, ignoreCase: false, out value)
            || !Enum.IsDefined(value)
            || !string.Equals(value.ToString(), raw, StringComparison.Ordinal))
        {
            errors.Add(new SettingsDraftFieldError(fieldPath, $"Unsupported value '{raw}'."));
            return false;
        }

        return true;
    }

    private EffectiveExecutionLimits? ValidateLimits(
        string evaluationsRaw,
        string executionTimeRaw,
        List<SettingsDraftFieldError> errors,
        out RequestedExecutionLimits? requestedLimits)
    {
        requestedLimits = null;

        var hasEvals = evaluationsRaw.Length > 0;
        var hasTime = executionTimeRaw.Length > 0;
        if (!hasEvals && !hasTime)
        {
            var defaultResult = EffectiveExecutionLimits.Create(null, ServerLimits);
            return defaultResult.Value;
        }

        long parsedEvals = 0;
        var evalsOk = false;
        if (!hasEvals)
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.RequestedCandidateEvaluations,
                "Candidate evaluations are required when an execution time limit is specified."));
        }
        else
        {
            evalsOk = TryParseCandidateEvaluations(evaluationsRaw, errors, out parsedEvals);
        }

        var parsedTime = TimeSpan.Zero;
        var timeOk = false;
        if (!hasTime)
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.RequestedExecutionTime,
                "Execution time is required when candidate evaluations are specified."));
        }
        else
        {
            timeOk = TryParseExecutionTime(executionTimeRaw, errors, out parsedTime);
        }

        if (!evalsOk || !timeOk)
        {
            if (evalsOk && parsedEvals > ServerLimits.MaximumCandidateEvaluations)
            {
                errors.Add(new SettingsDraftFieldError(
                    SettingsDraftFieldPaths.RequestedCandidateEvaluations,
                    $"Candidate evaluations must be between 1 and {ServerLimits.MaximumCandidateEvaluations}."));
            }

            if (timeOk && parsedTime > ServerLimits.MaximumExecutionTime)
            {
                errors.Add(new SettingsDraftFieldError(
                    SettingsDraftFieldPaths.RequestedExecutionTime,
                    $"Execution time must be positive and at most {ServerLimits.MaximumExecutionTime:c}."));
            }

            return null;
        }

        var candidateLimits = new RequestedExecutionLimits(parsedEvals, parsedTime);
        var effectiveResult = EffectiveExecutionLimits.Create(candidateLimits, ServerLimits);
        if (effectiveResult.IsSuccess && effectiveResult.Value is not null)
        {
            requestedLimits = candidateLimits;
            return effectiveResult.Value;
        }

        foreach (var domainError in effectiveResult.Errors)
        {
            errors.Add(MapDomainError(domainError));
        }

        return null;
    }

    private static bool TryParseCandidateEvaluations(
        string raw,
        List<SettingsDraftFieldError> errors,
        out long value)
    {
        value = 0;
        foreach (var character in raw)
        {
            if (character is < '0' or > '9')
            {
                errors.Add(new SettingsDraftFieldError(
                    SettingsDraftFieldPaths.RequestedCandidateEvaluations,
                    "Candidate evaluations must contain ASCII digits only."));
                return false;
            }
        }

        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.RequestedCandidateEvaluations,
                "Candidate evaluations exceed the supported integer range."));
            return false;
        }

        if (value <= 0)
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.RequestedCandidateEvaluations,
                "Candidate evaluations must be at least 1."));
            return false;
        }

        return true;
    }

    private static bool TryParseExecutionTime(
        string raw,
        List<SettingsDraftFieldError> errors,
        out TimeSpan value)
    {
        value = TimeSpan.Zero;
        if (!ExecutionTimePattern.IsMatch(raw)
            || !TimeSpan.TryParseExact(raw, "c", CultureInfo.InvariantCulture, out value))
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.RequestedExecutionTime,
                "Execution time must use invariant [d.]hh:mm:ss[.fffffff] format (for example, 00:00:10)."));
            return false;
        }

        if (value <= TimeSpan.Zero)
        {
            errors.Add(new SettingsDraftFieldError(
                SettingsDraftFieldPaths.RequestedExecutionTime,
                "Execution time must be greater than 00:00:00."));
            return false;
        }

        return true;
    }

    private static SettingsDraftFieldError MapDomainError(ValidationError error)
    {
        var field = error.Field switch
        {
            "settings.unit" => SettingsDraftFieldPaths.Unit,
            "settings.boundaryPolicy" => SettingsDraftFieldPaths.ActualCutBoundaryPolicy,
            "settings.minimumReusableLength" => SettingsDraftFieldPaths.MinReusableRemnant,
            "requestedLimits.candidateEvaluations" => SettingsDraftFieldPaths.RequestedCandidateEvaluations,
            "requestedLimits.executionTime" => SettingsDraftFieldPaths.RequestedExecutionTime,
            _ => error.Field
        };

        return new SettingsDraftFieldError(field, error.Reason);
    }
}
