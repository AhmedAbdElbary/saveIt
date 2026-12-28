using System.Globalization;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Canonical camelCase field paths matching <see cref="CuttingProblemFactory"/> and preflight validation.</summary>
public static class ManualDemandFieldPaths
{
    public const string Material = "material";
    public const string Profile = "profile";
    public const string DemandUnit = "demandUnit";
    public const string Demand = "demand";
    public const string Settings = "settings";

    public static string Row(int index)
    {
        return $"demand[{index}]";
    }

    public static string RowLineId(int index)
    {
        return $"demand[{index}].lineId";
    }

    public static string RowLength(int index)
    {
        return $"demand[{index}].length";
    }

    public static string RowQuantity(int index)
    {
        return $"demand[{index}].quantity";
    }
}

/// <summary>Single validation error attached to a canonical demand draft field path.</summary>
public sealed record ManualDemandFieldError(string Field, string Message);

/// <summary>Raw unparsed input values for one demand row.</summary>
public sealed record ManualDemandRowInput(string LineId, string Length, string Quantity);

/// <summary>Immutable snapshot of a single demand row in <see cref="ManualDemandDraft"/>.</summary>
public sealed record ManualDemandRowSnapshot(long RowId, int Index, string LineId, string Length, string Quantity);

/// <summary>Immutable snapshot of the manual demand draft state, validation errors, and preflighted problem.</summary>
public sealed record ManualDemandSnapshot(
    long InputRevision,
    string Material,
    string Profile,
    string DemandUnit,
    IReadOnlyList<ManualDemandRowSnapshot> Rows,
    ServerLimits ServerLimits,
    long TotalExpandedPieces,
    ValidatedSettingsDraft? SettingsDraft,
    CuttingProblem? Problem,
    IReadOnlyList<ManualDemandFieldError> Errors)
{
    /// <summary>Whether structural validation, limits, settings attachment, and fresh-bar preflight all pass.</summary>
    public bool IsValid
    {
        get
        {
            return Problem is not null && Errors.Count == 0;
        }
    }

    /// <summary>Returns whether any validation error is attached to the specified field path.</summary>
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

        return messages is null ? null : string.Join(" ", messages);
    }

    /// <summary>Returns all validation errors targeting the specified zero-based demand row.</summary>
    public IReadOnlyList<ManualDemandFieldError> GetRowErrors(int index)
    {
        var prefix = ManualDemandFieldPaths.Row(index);
        var matches = new List<ManualDemandFieldError>();
        foreach (var error in Errors)
        {
            if (string.Equals(error.Field, prefix, StringComparison.Ordinal)
                || error.Field.StartsWith($"{prefix}.", StringComparison.Ordinal))
            {
                matches.Add(error);
            }
        }

        return matches.AsReadOnly();
    }
}

/// <summary>
/// Manages a transient in-memory manual demand draft with an independent metric display unit,
/// lossless unit switching, exact domain validation, row/expanded-piece caps, ordinal <c>lineId</c>
/// uniqueness, fresh-bar preflight validation against <see cref="ValidatedSettingsDraft"/>, and
/// monotonic input revisions (TA-027).
/// </summary>
public sealed class ManualDemandDraft
{
    private readonly List<MutableDemandRow> _rows = [];
    private string _material = string.Empty;
    private string _profile = string.Empty;
    private string _demandUnit;
    private ValidatedSettingsDraft? _settingsDraft;
    private long _nextRowId = 1;
    private long _inputRevision;
    private ManualDemandSnapshot _current;

    /// <summary>Initializes a new manual demand draft bounded by the supplied server ceilings.</summary>
    public ManualDemandDraft(
        ServerLimits? serverLimits = null,
        ValidatedSettingsDraft? settingsDraft = null,
        string? initialDemandUnit = null)
    {
        ServerLimits = serverLimits ?? ServerLimits.Default;
        _settingsDraft = settingsDraft;
        _demandUnit = Normalize(initialDemandUnit);
        _current = BuildSnapshot(_inputRevision);
    }

    /// <summary>Raised whenever draft values, rows, settings attachment, or validation state change.</summary>
    public event Action<ManualDemandSnapshot>? Changed;

    /// <summary>Trusted server limits governing demand row and expanded-piece caps.</summary>
    public ServerLimits ServerLimits { get; }

    /// <summary>Latest immutable demand draft snapshot.</summary>
    public ManualDemandSnapshot Current
    {
        get
        {
            return _current;
        }
    }

    /// <summary>Monotonic revision incremented on each effective mutation.</summary>
    public long InputRevision
    {
        get
        {
            return _inputRevision;
        }
    }

    /// <summary>Whether the current draft passes structural and fresh-bar preflight validation.</summary>
    public bool IsValid
    {
        get
        {
            return _current.IsValid;
        }
    }

    /// <summary>Validated and fresh-bar-preflighted cutting problem when valid; otherwise <c>null</c>.</summary>
    public CuttingProblem? Problem
    {
        get
        {
            return _current.Problem;
        }
    }

    /// <summary>Currently attached validated settings draft used for fresh-bar preflight checks.</summary>
    public ValidatedSettingsDraft? SettingsDraft
    {
        get
        {
            return _settingsDraft;
        }
    }

    /// <summary>Updates the material group name without mutating trimming or composition rules.</summary>
    public ManualDemandSnapshot SetMaterial(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_material, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _material = next;
        return Commit();
    }

    /// <summary>Updates the profile group name without mutating trimming or composition rules.</summary>
    public ManualDemandSnapshot SetProfile(string? value)
    {
        var next = Normalize(value);
        if (string.Equals(_profile, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _profile = next;
        return Commit();
    }

    /// <summary>
    /// Updates the independent demand length unit (<c>mm</c>, <c>cm</c>, or <c>m</c>).
    /// When switching between valid units, parseable row lengths convert losslessly via
    /// <see cref="LengthOperations"/> while unparseable raw text and per-row source units are preserved.
    /// </summary>
    public ManualDemandSnapshot SetDemandUnit(string? unitText)
    {
        var nextRaw = Normalize(unitText);
        if (string.Equals(_demandUnit, nextRaw, StringComparison.Ordinal))
        {
            return _current;
        }

        var nextUnit = TryParseUnit(nextRaw);
        _demandUnit = nextRaw;
        if (nextUnit is null)
        {
            return Commit();
        }

        foreach (var row in _rows)
        {
            if (row.Length.Length == 0 || row.LengthSourceUnit is null)
            {
                row.LengthSourceUnit = nextUnit;
            }
            else if (TryConvertLength(row.Length, row.LengthSourceUnit, nextUnit, out var converted))
            {
                row.Length = converted;
                row.LengthSourceUnit = nextUnit;
            }
        }

        return Commit();
    }

    /// <summary>Attaches or clears the validated settings draft and re-runs fresh-bar preflight validation.</summary>
    public ManualDemandSnapshot SetSettingsDraft(ValidatedSettingsDraft? settingsDraft)
    {
        if (Equals(_settingsDraft, settingsDraft))
        {
            return _current;
        }

        _settingsDraft = settingsDraft;
        return Commit();
    }

    /// <summary>Appends a new demand row to the draft without silently truncating past the row cap.</summary>
    public ManualDemandSnapshot AddRow(string? lineId = null, string? length = null, string? quantity = null)
    {
        var row = new MutableDemandRow(
            _nextRowId++,
            Normalize(lineId),
            Normalize(length),
            Normalize(quantity),
            TryParseUnit(_demandUnit));
        _rows.Add(row);
        return Commit();
    }

    /// <summary>Updates the untrimmed line identifier for the row at <paramref name="index"/>.</summary>
    public ManualDemandSnapshot SetRowLineId(int index, string? lineId)
    {
        ValidateRowIndex(index);
        var next = Normalize(lineId);
        if (string.Equals(_rows[index].LineId, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _rows[index].LineId = next;
        return Commit();
    }

    /// <summary>Updates the raw piece length text for the row at <paramref name="index"/>.</summary>
    public ManualDemandSnapshot SetRowLength(int index, string? length)
    {
        ValidateRowIndex(index);
        var next = Normalize(length);
        var currentUnit = TryParseUnit(_demandUnit);
        var lengthChanged = !string.Equals(_rows[index].Length, next, StringComparison.Ordinal);
        var unitCanBeRebound = currentUnit is not null && _rows[index].LengthSourceUnit != currentUnit;
        if (!lengthChanged && !unitCanBeRebound)
        {
            return _current;
        }

        _rows[index].Length = next;
        if (lengthChanged || currentUnit is not null)
        {
            _rows[index].LengthSourceUnit = currentUnit;
        }

        return Commit();
    }

    /// <summary>Updates the raw piece quantity text for the row at <paramref name="index"/>.</summary>
    public ManualDemandSnapshot SetRowQuantity(int index, string? quantity)
    {
        ValidateRowIndex(index);
        var next = Normalize(quantity);
        if (string.Equals(_rows[index].Quantity, next, StringComparison.Ordinal))
        {
            return _current;
        }

        _rows[index].Quantity = next;
        return Commit();
    }

    /// <summary>Updates all fields of the row at <paramref name="index"/> atomically.</summary>
    public ManualDemandSnapshot UpdateRow(int index, string? lineId, string? length, string? quantity)
    {
        ValidateRowIndex(index);
        var nextLineId = Normalize(lineId);
        var nextLength = Normalize(length);
        var nextQuantity = Normalize(quantity);
        var row = _rows[index];

        var currentUnit = TryParseUnit(_demandUnit);
        var lineIdChanged = !string.Equals(row.LineId, nextLineId, StringComparison.Ordinal);
        var lengthChanged = !string.Equals(row.Length, nextLength, StringComparison.Ordinal);
        var quantityChanged = !string.Equals(row.Quantity, nextQuantity, StringComparison.Ordinal);
        var unitCanBeRebound = currentUnit is not null && row.LengthSourceUnit != currentUnit;
        if (!lineIdChanged && !lengthChanged && !quantityChanged && !unitCanBeRebound)
        {
            return _current;
        }

        row.LineId = nextLineId;
        if (lengthChanged || unitCanBeRebound)
        {
            row.Length = nextLength;
            row.LengthSourceUnit = currentUnit;
        }

        row.Quantity = nextQuantity;
        return Commit();
    }

    /// <summary>Removes the demand row at <paramref name="index"/>.</summary>
    public ManualDemandSnapshot RemoveRow(int index)
    {
        ValidateRowIndex(index);
        _rows.RemoveAt(index);
        return Commit();
    }

    /// <summary>Replaces all demand rows verbatim with the supplied raw inputs.</summary>
    public ManualDemandSnapshot ReplaceRows(IEnumerable<ManualDemandRowInput> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var sourceUnit = TryParseUnit(_demandUnit);
        var nextRows = new List<MutableDemandRow>();
        var nextRowId = _nextRowId;
        foreach (var input in rows)
        {
            if (input is null)
            {
                throw new ArgumentException("Demand row input must not be null.", nameof(rows));
            }

            nextRows.Add(new MutableDemandRow(
                nextRowId++,
                Normalize(input.LineId),
                Normalize(input.Length),
                Normalize(input.Quantity),
                sourceUnit));
        }

        _rows.Clear();
        _rows.AddRange(nextRows);
        _nextRowId = nextRowId;
        return Commit();
    }

    /// <summary>Clears material, profile, and rows while optionally setting an explicit demand unit.</summary>
    public ManualDemandSnapshot Reset(string? demandUnit = null)
    {
        _material = string.Empty;
        _profile = string.Empty;
        _demandUnit = Normalize(demandUnit);
        _rows.Clear();
        return Commit();
    }

    private ManualDemandSnapshot Commit()
    {
        _inputRevision++;
        _current = BuildSnapshot(_inputRevision);
        Changed?.Invoke(_current);
        return _current;
    }

    private ManualDemandSnapshot BuildSnapshot(long revision)
    {
        var errors = new List<ManualDemandFieldError>();
        var nameValidator = new NameValidator();
        var identifierValidator = new IdentifierValidator();

        AddDomainErrors(nameValidator.Validate(_material, ManualDemandFieldPaths.Material).Errors, errors);
        AddDomainErrors(nameValidator.Validate(_profile, ManualDemandFieldPaths.Profile).Errors, errors);
        var demandUnit = ParseDemandUnit(_demandUnit, errors);

        var rowSnapshots = new List<ManualDemandRowSnapshot>(_rows.Count);
        var parsedPieces = new List<RequiredPiece>(_rows.Count);
        var seenLineIds = new HashSet<string>(StringComparer.Ordinal);
        long expandedForLimit = 0;
        long totalExpandedPieces = 0;
        var allRowsParsed = true;

        if (_rows.Count == 0)
        {
            errors.Add(new ManualDemandFieldError(ManualDemandFieldPaths.Demand, "At least one demand row is required."));
            allRowsParsed = false;
        }
        else if (_rows.Count > ServerLimits.Demand.MaximumDemandRows)
        {
            errors.Add(new ManualDemandFieldError(
                ManualDemandFieldPaths.Demand,
                $"Demand must not exceed {ServerLimits.Demand.MaximumDemandRows} rows."));
            allRowsParsed = false;
        }

        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            rowSnapshots.Add(new ManualDemandRowSnapshot(row.RowId, i, row.LineId, row.Length, row.Quantity));

            if (i >= ServerLimits.Demand.MaximumDemandRows)
            {
                if (TryParsePositiveQuantityValue(row.Quantity, out var extraQuantity))
                {
                    totalExpandedPieces = extraQuantity > long.MaxValue - totalExpandedPieces
                        ? long.MaxValue
                        : totalExpandedPieces + extraQuantity;
                }

                continue;
            }

            var idResult = identifierValidator.Validate(row.LineId, ManualDemandFieldPaths.RowLineId(i));
            var lineIdOk = idResult.IsSuccess;
            if (!lineIdOk)
            {
                AddDomainErrors(idResult.Errors, errors);
                allRowsParsed = false;
            }
            else if (idResult.Value is { } validId && !seenLineIds.Add(validId))
            {
                errors.Add(new ManualDemandFieldError(
                    ManualDemandFieldPaths.RowLineId(i),
                    "Line identifiers must be unique using ordinal comparison."));
                lineIdOk = false;
                allRowsParsed = false;
            }

            var lengthOk = TryParseLength(
                row.Length,
                demandUnit is null ? null : (row.LengthSourceUnit ?? demandUnit),
                ManualDemandFieldPaths.RowLength(i),
                errors,
                out var parsedLength);
            if (!lengthOk)
            {
                allRowsParsed = false;
            }

            var quantityOk = TryParseQuantity(
                row.Quantity,
                ManualDemandFieldPaths.RowQuantity(i),
                ServerLimits.Demand.MaximumExpandedPieces,
                ref expandedForLimit,
                ref totalExpandedPieces,
                errors,
                out var parsedQuantity);
            if (!quantityOk)
            {
                allRowsParsed = false;
            }

            if (lineIdOk && lengthOk && quantityOk && idResult.Value is { } pieceId)
            {
                parsedPieces.Add(new RequiredPiece(pieceId, parsedLength, parsedQuantity));
            }
        }

        CuttingProblem? problem = null;
        if (_settingsDraft is null)
        {
            errors.Add(new ManualDemandFieldError(
                ManualDemandFieldPaths.Settings,
                "Valid cutting settings are required before submission."));
        }
        else if (errors.Count == 0 && allRowsParsed && demandUnit is not null)
        {
            var problemResult = CuttingProblemFactory.Create(
                _material,
                _profile,
                _settingsDraft.Settings,
                parsedPieces,
                ServerLimits.Demand);

            if (!problemResult.IsSuccess || problemResult.Value is null)
            {
                AddDomainErrors(problemResult.Errors, errors);
            }
            else
            {
                var preflightResult = JobSubmissionPreflightValidator.ValidateFreshBarFeasibility(problemResult.Value);
                if (!preflightResult.IsSuccess || preflightResult.Value is null)
                {
                    AddDomainErrors(preflightResult.Errors, errors);
                }
                else
                {
                    problem = preflightResult.Value;
                }
            }
        }

        return new ManualDemandSnapshot(
            revision,
            _material,
            _profile,
            _demandUnit,
            rowSnapshots.AsReadOnly(),
            ServerLimits,
            totalExpandedPieces,
            _settingsDraft,
            problem,
            errors.AsReadOnly());
    }

    private void ValidateRowIndex(int index)
    {
        if (index < 0 || index >= _rows.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Row index is out of range.");
        }
    }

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

    private static LengthUnit? ParseDemandUnit(string raw, List<ManualDemandFieldError> errors)
    {
        if (raw.Length == 0)
        {
            errors.Add(new ManualDemandFieldError(ManualDemandFieldPaths.DemandUnit, "Select a demand length unit."));
            return null;
        }

        var unit = TryParseUnit(raw);
        if (unit is not null)
        {
            return unit;
        }

        errors.Add(new ManualDemandFieldError(
            ManualDemandFieldPaths.DemandUnit,
            "Demand length unit must be 'mm', 'cm', or 'm'."));
        return null;
    }

    private static bool TryConvertLength(
        string raw,
        LengthUnit previousUnit,
        LengthUnit nextUnit,
        out string convertedText)
    {
        convertedText = raw;
        if (previousUnit == nextUnit)
        {
            return true;
        }

        try
        {
            var parsed = LengthOperations.Parse(raw, previousUnit, allowZero: false);
            var converted = LengthOperations.WithDisplayUnit(parsed, nextUnit);
            convertedText = LengthOperations.Format(converted);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryParseLength(
        string raw,
        LengthUnit? unit,
        string fieldPath,
        List<ManualDemandFieldError> errors,
        out Length value)
    {
        value = default;
        if (raw.Length == 0)
        {
            errors.Add(new ManualDemandFieldError(fieldPath, "This value is required."));
            return false;
        }

        if (unit is null)
        {
            return false;
        }

        try
        {
            value = LengthOperations.Parse(raw, unit, allowZero: false);
            return true;
        }
        catch (FormatException ex)
        {
            errors.Add(new ManualDemandFieldError(fieldPath, ex.Message));
            return false;
        }
        catch (OverflowException)
        {
            errors.Add(new ManualDemandFieldError(fieldPath, "Value exceeds the supported numeric range."));
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            errors.Add(new ManualDemandFieldError(fieldPath, "Length must be greater than 0 and at most 10 km."));
            return false;
        }
    }

    private static bool TryParsePositiveQuantityValue(string raw, out long value)
    {
        value = 0;
        if (raw.Length == 0)
        {
            return false;
        }

        foreach (var character in raw)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    private static bool TryParseQuantity(
        string raw,
        string fieldPath,
        long maxExpandedPieces,
        ref long expandedForLimit,
        ref long totalExpandedPieces,
        List<ManualDemandFieldError> errors,
        out long value)
    {
        value = 0;
        if (raw.Length == 0)
        {
            errors.Add(new ManualDemandFieldError(fieldPath, "This value is required."));
            return false;
        }

        foreach (var character in raw)
        {
            if (character is < '0' or > '9')
            {
                errors.Add(new ManualDemandFieldError(fieldPath, "Quantity must contain ASCII digits only."));
                return false;
            }
        }

        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            errors.Add(new ManualDemandFieldError(fieldPath, "Quantity exceeds the supported integer range."));
            return false;
        }

        if (value <= 0)
        {
            errors.Add(new ManualDemandFieldError(fieldPath, "Quantity must be positive."));
            return false;
        }

        totalExpandedPieces = value > long.MaxValue - totalExpandedPieces
            ? long.MaxValue
            : totalExpandedPieces + value;

        if (value > maxExpandedPieces - expandedForLimit)
        {
            errors.Add(new ManualDemandFieldError(
                fieldPath,
                $"Expanded demand must not exceed {maxExpandedPieces} pieces."));
            return false;
        }

        expandedForLimit = checked(expandedForLimit + value);
        return true;
    }

    private static void AddDomainErrors(
        IReadOnlyList<ValidationError> source,
        List<ManualDemandFieldError> target)
    {
        foreach (var error in source)
        {
            target.Add(new ManualDemandFieldError(error.Field, error.Reason));
        }
    }

    private sealed class MutableDemandRow
    {
        public MutableDemandRow(
            long rowId,
            string lineId,
            string length,
            string quantity,
            LengthUnit? lengthSourceUnit)
        {
            RowId = rowId;
            LineId = lineId;
            Length = length;
            Quantity = quantity;
            LengthSourceUnit = lengthSourceUnit;
        }

        public long RowId { get; }

        public string LineId { get; set; }

        public string Length { get; set; }

        public string Quantity { get; set; }

        public LengthUnit? LengthSourceUnit { get; set; }
    }
}
