using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Jobs;

/// <summary>Result of validating a raw idempotency key without silent trimming.</summary>
public enum IdempotencyKeyValidationStatus { Valid, Missing, InvalidFormat }

/// <summary>Enforces strict ASCII non-whitespace grammar and length bounds for idempotency keys.</summary>
public static class IdempotencyKeyRules
{
    public const int MaxLength = 128;

    /// <summary>Validates a key as 1..128 printable US-ASCII characters (<c>0x21..0x7E</c>) without trimming.</summary>
    public static IdempotencyKeyValidationStatus Validate(string? key, out string message)
    {
        if (string.IsNullOrEmpty(key)) { message = "An Idempotency-Key header is required."; return IdempotencyKeyValidationStatus.Missing; }
        if (key.Length > MaxLength) { message = $"Idempotency-Key must not exceed {MaxLength} characters."; return IdempotencyKeyValidationStatus.InvalidFormat; }
        foreach (var ch in key)
        {
            if (ch < 0x21 || ch > 0x7E) { message = "Idempotency-Key must contain only printable ASCII characters without whitespace."; return IdempotencyKeyValidationStatus.InvalidFormat; }
        }
        message = string.Empty;
        return IdempotencyKeyValidationStatus.Valid;
    }
}

/// <summary>Immutable normalized request fingerprint and canonical demand snapshot for idempotent replay.</summary>
public sealed class RequestFingerprint : IEquatable<RequestFingerprint>
{
    internal RequestFingerprint(string value, int schemaVersion, string unitSymbol, IReadOnlyList<RequiredPiece> canonicalDemand)
    {
        Value = value; SchemaVersion = schemaVersion; UnitSymbol = unitSymbol; CanonicalDemand = canonicalDemand;
    }

    public string Value { get; }
    public int SchemaVersion { get; }
    public string UnitSymbol { get; }
    public IReadOnlyList<RequiredPiece> CanonicalDemand { get; }

    public bool Equals(RequestFingerprint? other) { return other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal); }
    public override bool Equals(object? obj) { return Equals(obj as RequestFingerprint); }
    public override int GetHashCode() { return StringComparer.Ordinal.GetHashCode(Value); }
    public override string ToString() { return Value; }
}

/// <summary>Computes deterministic SHA-256 request fingerprints independent of server-default limits.</summary>
public static class RequestFingerprintCalculator
{
    public const int SupportedSchemaVersion = 1;

    /// <summary>Computes the canonical fingerprint; omitted <paramref name="requestedLimits"/> remain absent so server default changes never alter replay identity.</summary>
    public static RequestFingerprint Compute(
        CuttingProblem problem, RequestedExecutionLimits? requestedLimits = null, int schemaVersion = SupportedSchemaVersion)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (schemaVersion != SupportedSchemaVersion) { throw new ArgumentOutOfRangeException(nameof(schemaVersion), "Only schema version 1 is supported."); }
        var unit = problem.Settings.Unit ?? throw new ArgumentException("Cutting settings must specify an explicit display unit.", nameof(problem));

        var canonicalDemand = problem.Pieces.OrderBy(static piece => piece.LineId, StringComparer.Ordinal).ToArray();
        var writer = new ArrayBufferWriter<byte>(256);
        WriteInt32(writer, schemaVersion);
        WriteString(writer, unit.Symbol);
        WriteString(writer, problem.Material);
        WriteString(writer, problem.Profile);

        var s = problem.Settings;
        WriteInt64(writer, s.StockLength.InternalValue);
        WriteInt64(writer, s.BladeWidth.InternalValue);
        WriteString(writer, s.KerfAccountingMode.ToString());
        WriteString(writer, s.BoundaryPolicy.ToString());
        WriteInt64(writer, s.StartTrim.InternalValue);
        WriteInt64(writer, s.EndTrim.InternalValue);
        WriteInt64(writer, s.MinimumReusableLength.InternalValue);
        WriteString(writer, s.Objective.ToString());

        if (requestedLimits is null) { writer.GetSpan(1)[0] = 0; writer.Advance(1); }
        else
        {
            writer.GetSpan(1)[0] = 1; writer.Advance(1);
            WriteInt64(writer, requestedLimits.CandidateEvaluations);
            WriteInt64(writer, requestedLimits.ExecutionTime.Ticks);
        }

        WriteInt32(writer, canonicalDemand.Length);
        foreach (var piece in canonicalDemand)
        {
            WriteString(writer, piece.LineId ?? throw new ArgumentException("Demand row line identifier must not be null.", nameof(problem)));
            WriteInt64(writer, piece.Length.InternalValue);
            WriteInt64(writer, piece.Quantity);
        }

        return new RequestFingerprint(Convert.ToHexStringLower(SHA256.HashData(writer.WrittenSpan)),
            schemaVersion, unit.Symbol, Array.AsReadOnly(canonicalDemand));
    }

    private static void WriteInt32(IBufferWriter<byte> writer, int value) { BinaryPrimitives.WriteInt32LittleEndian(writer.GetSpan(4), value); writer.Advance(4); }
    private static void WriteInt64(IBufferWriter<byte> writer, long value) { BinaryPrimitives.WriteInt64LittleEndian(writer.GetSpan(8), value); writer.Advance(8); }
    private static void WriteString(IBufferWriter<byte> writer, string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        WriteInt32(writer, byteCount);
        writer.Advance(Encoding.UTF8.GetBytes(value, writer.GetSpan(byteCount)));
    }
}
