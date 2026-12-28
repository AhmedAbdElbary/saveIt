using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Application.Configuration;

/// <summary>Approved constants for the versioned portable settings file contract (v1).</summary>
public static class PortableSettingsConstants
{
    /// <summary>The only supported portable settings schema version in Phase 1.</summary>
    public const int SupportedSchemaVersion = 1;

    /// <summary>Exact ordinal discriminator distinguishing portable settings files from other JSON payloads.</summary>
    public const string FormatDiscriminator = "cutting-optimizer-settings";

    /// <summary>Inclusive maximum portable settings file size (1 MiB).</summary>
    public const int MaxFileSizeBytes = 1_048_576;

    /// <summary>Maximum allowed JSON nesting depth.</summary>
    public const int MaxJsonDepth = 32;
}

/// <summary>Machine-readable error codes for portable settings validation and file parsing (aligned with v1 API codes).</summary>
public static class PortableSettingsErrorCodes
{
    public const string PayloadTooLarge = "payload_too_large";
    public const string InvalidJson = "invalid_json";
    public const string UnknownProperty = "unknown_property";
    public const string DuplicateProperty = "duplicate_property";
    public const string Required = "required";
    public const string InvalidFormat = "invalid_format";
    public const string InvalidLengthPrecision = "invalid_length_precision";
    public const string OutOfRange = "out_of_range";
    public const string UnsupportedEnumValue = "unsupported_enum_value";
    public const string UnsupportedSchemaVersion = "unsupported_schema_version";
    public const string IncompatiblePolicy = "incompatible_policy";
    public const string LimitExceeded = "limit_exceeded";
}

/// <summary>Immutable error entry for portable settings import/export failures.</summary>
/// <param name="Field">Exact camelCase JSON path (empty string for file-level or root-object errors).</param>
/// <param name="Code">Stable machine-readable code from <see cref="PortableSettingsErrorCodes"/>.</param>
/// <param name="Message">Human-readable failure explanation.</param>
public sealed record SettingsFileError(string Field, string Code, string Message);

/// <summary>Immutable outcome containing either a non-null value or a non-empty error snapshot.</summary>
public sealed class SettingsFileResult<T> where T : class
{
    private SettingsFileResult(T? value, IReadOnlyList<SettingsFileError> errors)
    {
        Value = value;
        Errors = errors;
    }

    /// <summary>Produced value when <see cref="IsSuccess"/> is true; otherwise null.</summary>
    public T? Value { get; }

    /// <summary>Immutable error snapshot; empty only when <see cref="IsSuccess"/> is true.</summary>
    public IReadOnlyList<SettingsFileError> Errors { get; }

    /// <summary>Indicates that import/export validation succeeded without errors.</summary>
    public bool IsSuccess
    {
        get
        {
            return Value is not null;
        }
    }

    /// <summary>Creates a successful result with no errors.</summary>
    public static SettingsFileResult<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new SettingsFileResult<T>(value, Array.AsReadOnly(Array.Empty<SettingsFileError>()));
    }

    /// <summary>Creates a failed result holding an immutable defensive copy of the supplied errors.</summary>
    public static SettingsFileResult<T> Failure(IEnumerable<SettingsFileError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var snapshot = errors.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(error => error is null))
        {
            throw new ArgumentException("Failure requires at least one non-null settings file error.", nameof(errors));
        }

        return new SettingsFileResult<T>(null, Array.AsReadOnly(snapshot));
    }

    /// <summary>Creates a failed result with a single error entry.</summary>
    public static SettingsFileResult<T> Failure(string field, string code, string message)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return Failure([new SettingsFileError(field, code, message)]);
    }
}

/// <summary>Immutable portable settings snapshot excluding job demand, results, ownership, and server ceilings.</summary>
public sealed class PortableSettingsSnapshot
{
    public PortableSettingsSnapshot(
        CuttingSettings settings,
        RequestedExecutionLimits? requestedLimits = null)
    {
        Settings = settings;
        RequestedLimits = requestedLimits;
    }

    /// <summary>Physical and policy settings snapshot.</summary>
    public CuttingSettings Settings { get; }

    /// <summary>Optional user-requested stricter execution budgets; omitted on export when null.</summary>
    public RequestedExecutionLimits? RequestedLimits { get; }
}

/// <summary>JSON-free Application boundary for stateless portable settings file import and export.</summary>
public interface IPortableSettingsSerializer
{
    /// <summary>
    /// Validates and imports a portable settings payload from UTF-8 bytes without mutating any persistent state.
    /// When <paramref name="serverLimits"/> is omitted, <see cref="ServerLimits.Default"/> ceilings are enforced.
    /// </summary>
    SettingsFileResult<PortableSettingsSnapshot> Import(
        ReadOnlySpan<byte> utf8Bytes,
        ServerLimits? serverLimits = null);

    /// <summary>
    /// Reads at most <see cref="PortableSettingsConstants.MaxFileSizeBytes"/> + 1 bytes from <paramref name="stream"/>,
    /// then validates and imports the portable settings payload.
    /// When <paramref name="serverLimits"/> is omitted, <see cref="ServerLimits.Default"/> ceilings are enforced.
    /// </summary>
    Task<SettingsFileResult<PortableSettingsSnapshot>> ImportAsync(
        Stream stream,
        ServerLimits? serverLimits = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates and exports a portable settings snapshot in canonical format.
    /// Physical rules and positivity of optional <see cref="PortableSettingsSnapshot.RequestedLimits"/> are always checked;
    /// ceiling caps are enforced only when <paramref name="serverLimits"/> is explicitly supplied.
    /// </summary>
    SettingsFileResult<byte[]> Export(
        PortableSettingsSnapshot snapshot,
        ServerLimits? serverLimits = null);
}
