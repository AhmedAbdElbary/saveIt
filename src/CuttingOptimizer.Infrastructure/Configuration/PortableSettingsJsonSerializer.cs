using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Infrastructure.Configuration;

/// <summary>
/// Strict, stateless v1 portable settings JSON adapter conforming to docs/portable-settings-contract.md.
/// Uses UTF-8 without BOM, enforces the 1 MiB cap and MaxDepth=32, rejects comments/trailing commas/unknowns/duplicates/nulls,
/// and exports canonical 2-space LF JSON with explicit defaults.
/// </summary>
public sealed class PortableSettingsJsonSerializer : IPortableSettingsSerializer
{
    private const int StreamReadChunkBytes = 16_384;
    private const int MaxDiagnostics = 64;
    private const int MaxDiagnosticPathLength = 256;
    private const int MaxDiagnosticMessageLength = 512;
    private const int MaxTotalDiagnosticChars = 16_384;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly JsonReaderOptions StrictReaderOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = PortableSettingsConstants.MaxJsonDepth
    };

    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Indented = true,
        IndentCharacter = ' ',
        IndentSize = 2,
        NewLine = "\n",
        SkipValidation = false
    };

    private static readonly Regex ExecutionTimePattern = new(
        @"^(?:[0-9]+\.)?[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    /// <inheritdoc />
    public SettingsFileResult<PortableSettingsSnapshot> Import(
        ReadOnlySpan<byte> utf8Bytes,
        ServerLimits? serverLimits = null)
    {
        if (utf8Bytes.Length > PortableSettingsConstants.MaxFileSizeBytes)
        {
            return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                string.Empty,
                PortableSettingsErrorCodes.PayloadTooLarge,
                $"Settings file must not exceed {PortableSettingsConstants.MaxFileSizeBytes} bytes.");
        }

        if (utf8Bytes.IsEmpty)
        {
            return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "Settings file must not be empty.");
        }

        if (utf8Bytes.StartsWith(Utf8Bom))
        {
            return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "UTF-8 byte order mark (BOM) is not permitted.");
        }

        try
        {
            StrictUtf8.GetCharCount(utf8Bytes);
        }
        catch (DecoderFallbackException)
        {
            return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "Settings file contains invalid UTF-8 byte sequences.");
        }

        var effectiveServerLimits = serverLimits ?? ServerLimits.Default;
        var diagnostics = new DiagnosticCollector();
        var state = new ParsedRootState();

        try
        {
            var reader = new Utf8JsonReader(utf8Bytes, StrictReaderOptions);
            if (!ReadRootObject(ref reader, state, diagnostics))
            {
                return SettingsFileResult<PortableSettingsSnapshot>.Failure(diagnostics.Errors);
            }

            if (reader.Read())
            {
                diagnostics.Add(
                    string.Empty,
                    PortableSettingsErrorCodes.InvalidJson,
                    "Unexpected trailing content after the root JSON object.");
                return SettingsFileResult<PortableSettingsSnapshot>.Failure(diagnostics.Errors);
            }
        }
        catch (JsonException)
        {
            return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "Settings file failed strict JSON parsing.");
        }
        catch (InvalidOperationException)
        {
            return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "Settings file contains invalid Unicode text.");
        }

        return BuildAndValidateSnapshot(state, effectiveServerLimits, diagnostics);
    }

    /// <inheritdoc />
    public async Task<SettingsFileResult<PortableSettingsSnapshot>> ImportAsync(
        Stream stream,
        ServerLimits? serverLimits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var maxAllowed = PortableSettingsConstants.MaxFileSizeBytes;
        var buffer = new byte[Math.Min(StreamReadChunkBytes, maxAllowed + 1)];
        var totalRead = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var remaining = (maxAllowed + 1) - totalRead;
            if (remaining <= 0)
            {
                return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                    string.Empty,
                    PortableSettingsErrorCodes.PayloadTooLarge,
                    $"Settings file must not exceed {maxAllowed} bytes.");
            }

            if (totalRead == buffer.Length)
            {
                var nextSize = Math.Min(buffer.Length * 2, maxAllowed + 1);
                Array.Resize(ref buffer, nextSize);
            }

            var toRead = Math.Min(buffer.Length - totalRead, remaining);
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, toRead), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxAllowed)
            {
                return SettingsFileResult<PortableSettingsSnapshot>.Failure(
                    string.Empty,
                    PortableSettingsErrorCodes.PayloadTooLarge,
                    $"Settings file must not exceed {maxAllowed} bytes.");
            }
        }

        return Import(buffer.AsSpan(0, totalRead), serverLimits);
    }

    /// <inheritdoc />
    public SettingsFileResult<byte[]> Export(
        PortableSettingsSnapshot snapshot,
        ServerLimits? serverLimits = null)
    {
        var errors = PortableSettingsValidator.ValidateForExport(snapshot, serverLimits);
        if (errors.Count != 0)
        {
            return SettingsFileResult<byte[]>.Failure(errors);
        }

        var settings = snapshot.Settings;
        var unit = settings.Unit!;
        var buffer = new ArrayBufferWriter<byte>(512);

        using (var writer = new Utf8JsonWriter(buffer, CanonicalWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", PortableSettingsConstants.SupportedSchemaVersion);
            writer.WriteString("format", PortableSettingsConstants.FormatDiscriminator);
            writer.WriteString("unit", unit.Symbol);
            writer.WriteString("stockLength", FormatLengthInUnit(settings.StockLength, unit));
            writer.WriteString("bladeWidth", FormatLengthInUnit(settings.BladeWidth, unit));
            writer.WriteString("kerfAccountingMode", settings.KerfAccountingMode.ToString());
            writer.WriteString("actualCutBoundaryPolicy", settings.BoundaryPolicy.ToString());
            writer.WriteString("startTrim", FormatLengthInUnit(settings.StartTrim, unit));
            writer.WriteString("endTrim", FormatLengthInUnit(settings.EndTrim, unit));
            writer.WriteString("minReusableRemnant", FormatLengthInUnit(settings.MinimumReusableLength, unit));
            writer.WriteString("objective", settings.Objective.ToString());

            if (snapshot.RequestedLimits is { } limits)
            {
                writer.WriteStartObject("requestedLimits");
                writer.WriteNumber("candidateEvaluations", limits.CandidateEvaluations);
                writer.WriteString("executionTime", limits.ExecutionTime.ToString("c", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return SettingsFileResult<byte[]>.Success(buffer.WrittenSpan.ToArray());
    }

    private static bool ReadRootObject(
        ref Utf8JsonReader reader,
        ParsedRootState state,
        DiagnosticCollector diagnostics)
    {
        if (!reader.Read())
        {
            diagnostics.Add(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "Settings file must not be empty or whitespace only.");
            return false;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            diagnostics.Add(
                string.Empty,
                PortableSettingsErrorCodes.InvalidJson,
                "Settings file root value must be a JSON object.");
            return false;
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return true;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                diagnostics.Add(
                    string.Empty,
                    PortableSettingsErrorCodes.InvalidJson,
                    "Expected a JSON property name inside the root object.");
                return false;
            }

            var name = ReadPropertyName(ref reader);
            if (!reader.Read())
            {
                var boundedEofPath = TruncateText(name, MaxDiagnosticPathLength);
                diagnostics.Add(
                    boundedEofPath,
                    PortableSettingsErrorCodes.InvalidJson,
                    "Unexpected end of JSON while reading property value.");
                return false;
            }

            if (!seenKeys.Add(name))
            {
                var boundedPath = TruncateText(name, MaxDiagnosticPathLength);
                if (diagnostics.CanAdd)
                {
                    diagnostics.Add(
                        boundedPath,
                        PortableSettingsErrorCodes.DuplicateProperty,
                        $"Duplicate property '{boundedPath}' is not permitted.");
                }
                else
                {
                    diagnostics.MarkError();
                }

                ConsumeValueValidatingDuplicates(ref reader, boundedPath, diagnostics);
                continue;
            }

            ReadRootPropertyValue(ref reader, name, state, diagnostics);
        }

        diagnostics.Add(
            string.Empty,
            PortableSettingsErrorCodes.InvalidJson,
            "Unexpected end of JSON inside the root object.");
        return false;
    }

    private static void ReadRootPropertyValue(
        ref Utf8JsonReader reader,
        string name,
        ParsedRootState state,
        DiagnosticCollector diagnostics)
    {
        switch (name)
        {
            case "schemaVersion":
                state.HasSchemaVersion = true;
                ReadSchemaVersion(ref reader, state, diagnostics);
                break;
            case "format":
                state.HasFormat = true;
                state.Format = ReadStrictString(ref reader, "format", diagnostics);
                break;
            case "unit":
                state.HasUnit = true;
                state.Unit = ReadStrictString(ref reader, "unit", diagnostics);
                break;
            case "stockLength":
                state.HasStockLength = true;
                state.StockLength = ReadStrictString(ref reader, "stockLength", diagnostics);
                break;
            case "bladeWidth":
                state.HasBladeWidth = true;
                state.BladeWidth = ReadStrictString(ref reader, "bladeWidth", diagnostics);
                break;
            case "kerfAccountingMode":
                state.HasKerfAccountingMode = true;
                state.KerfAccountingMode = ReadStrictString(ref reader, "kerfAccountingMode", diagnostics);
                break;
            case "actualCutBoundaryPolicy":
                state.HasActualCutBoundaryPolicy = true;
                state.ActualCutBoundaryPolicy = ReadStrictString(ref reader, "actualCutBoundaryPolicy", diagnostics);
                break;
            case "startTrim":
                state.HasStartTrim = true;
                state.StartTrim = ReadStrictString(ref reader, "startTrim", diagnostics);
                break;
            case "endTrim":
                state.HasEndTrim = true;
                state.EndTrim = ReadStrictString(ref reader, "endTrim", diagnostics);
                break;
            case "minReusableRemnant":
                state.HasMinReusableRemnant = true;
                state.MinReusableRemnant = ReadStrictString(ref reader, "minReusableRemnant", diagnostics);
                break;
            case "objective":
                state.HasObjective = true;
                state.Objective = ReadStrictString(ref reader, "objective", diagnostics);
                break;
            case "requestedLimits":
                state.HasRequestedLimits = true;
                ReadRequestedLimitsObject(ref reader, state, diagnostics);
                break;
            default:
                var boundedPath = TruncateText(name, MaxDiagnosticPathLength);
                if (diagnostics.CanAdd)
                {
                    diagnostics.Add(
                        boundedPath,
                        PortableSettingsErrorCodes.UnknownProperty,
                        $"Unknown property '{boundedPath}' is not permitted.");
                }
                else
                {
                    diagnostics.MarkError();
                }

                ConsumeValueValidatingDuplicates(ref reader, boundedPath, diagnostics);
                break;
        }
    }

    private static void ReadSchemaVersion(
        ref Utf8JsonReader reader,
        ParsedRootState state,
        DiagnosticCollector diagnostics)
    {
        if (reader.TokenType != JsonTokenType.Number || !IsStrictIntegerToken(reader.ValueSpan))
        {
            diagnostics.Add(
                "schemaVersion",
                PortableSettingsErrorCodes.InvalidFormat,
                "schemaVersion must be an exact JSON integer.");
            ConsumeValueValidatingDuplicates(ref reader, "schemaVersion", diagnostics);
            return;
        }

        if (!TryParseInt32FromToken(reader.ValueSpan, out var version))
        {
            diagnostics.Add(
                "schemaVersion",
                PortableSettingsErrorCodes.UnsupportedSchemaVersion,
                $"Only schemaVersion {PortableSettingsConstants.SupportedSchemaVersion} is supported.");
            return;
        }

        if (version != PortableSettingsConstants.SupportedSchemaVersion)
        {
            diagnostics.Add(
                "schemaVersion",
                PortableSettingsErrorCodes.UnsupportedSchemaVersion,
                $"Unsupported schemaVersion '{version}'. Only version {PortableSettingsConstants.SupportedSchemaVersion} is supported.");
        }
    }

    private static void ReadRequestedLimitsObject(
        ref Utf8JsonReader reader,
        ParsedRootState state,
        DiagnosticCollector diagnostics)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            diagnostics.Add(
                "requestedLimits",
                PortableSettingsErrorCodes.InvalidFormat,
                "requestedLimits must be a JSON object when provided.");
            ConsumeValueValidatingDuplicates(ref reader, "requestedLimits", diagnostics);
            return;
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                diagnostics.Add(
                    "requestedLimits",
                    PortableSettingsErrorCodes.InvalidJson,
                    "Expected a JSON property name inside requestedLimits.");
                return;
            }

            var name = ReadPropertyName(ref reader);
            if (!reader.Read())
            {
                var boundedEofPath = AppendBoundedPath("requestedLimits", name);
                diagnostics.Add(
                    boundedEofPath,
                    PortableSettingsErrorCodes.InvalidJson,
                    "Unexpected end of JSON while reading requestedLimits property value.");
                return;
            }

            if (!seenKeys.Add(name))
            {
                var boundedPath = AppendBoundedPath("requestedLimits", name);
                if (diagnostics.CanAdd)
                {
                    diagnostics.Add(
                        boundedPath,
                        PortableSettingsErrorCodes.DuplicateProperty,
                        $"Duplicate property '{boundedPath}' is not permitted.");
                }
                else
                {
                    diagnostics.MarkError();
                }

                ConsumeValueValidatingDuplicates(ref reader, boundedPath, diagnostics);
                continue;
            }

            switch (name)
            {
                case "candidateEvaluations":
                    state.HasCandidateEvaluations = true;
                    ReadCandidateEvaluations(ref reader, state, diagnostics);
                    break;
                case "executionTime":
                    state.HasExecutionTime = true;
                    state.ExecutionTimeText = ReadStrictString(ref reader, "requestedLimits.executionTime", diagnostics);
                    break;
                default:
                    var boundedPath = AppendBoundedPath("requestedLimits", name);
                    if (diagnostics.CanAdd)
                    {
                        diagnostics.Add(
                            boundedPath,
                            PortableSettingsErrorCodes.UnknownProperty,
                            $"Unknown property '{boundedPath}' is not permitted.");
                    }
                    else
                    {
                        diagnostics.MarkError();
                    }

                    ConsumeValueValidatingDuplicates(ref reader, boundedPath, diagnostics);
                    break;
            }
        }

        throw new JsonException("Unexpected end of JSON inside requestedLimits.");
    }

    private static void ReadCandidateEvaluations(
        ref Utf8JsonReader reader,
        ParsedRootState state,
        DiagnosticCollector diagnostics)
    {
        const string path = "requestedLimits.candidateEvaluations";
        if (reader.TokenType != JsonTokenType.Number || !IsStrictIntegerToken(reader.ValueSpan))
        {
            diagnostics.Add(
                path,
                PortableSettingsErrorCodes.InvalidFormat,
                "candidateEvaluations must be an exact JSON integer.");
            ConsumeValueValidatingDuplicates(ref reader, path, diagnostics);
            return;
        }

        if (!TryParseInt64FromToken(reader.ValueSpan, out var value))
        {
            diagnostics.Add(
                path,
                PortableSettingsErrorCodes.OutOfRange,
                "candidateEvaluations is outside the supported Int64 range.");
            return;
        }

        state.CandidateEvaluations = value;
    }

    private static string? ReadStrictString(
        ref Utf8JsonReader reader,
        string path,
        DiagnosticCollector diagnostics)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return reader.GetString();
        }

        var boundedPath = TruncateText(path, MaxDiagnosticPathLength);
        var message = reader.TokenType == JsonTokenType.Null
            ? $"Explicit null is not permitted for '{boundedPath}'."
            : $"Property '{boundedPath}' must be a JSON string.";
        diagnostics.Add(boundedPath, PortableSettingsErrorCodes.InvalidFormat, message);
        ConsumeValueValidatingDuplicates(ref reader, boundedPath, diagnostics);
        return null;
    }

    private static string ReadPropertyName(ref Utf8JsonReader reader)
    {
        return reader.GetString()
            ?? throw new InvalidOperationException("Property name could not be decoded.");
    }

    private static void ConsumeValueValidatingDuplicates(
        ref Utf8JsonReader reader,
        string path,
        DiagnosticCollector diagnostics)
    {
        if (reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
        {
            return;
        }

        var boundedRootPath = TruncateText(path, MaxDiagnosticPathLength);
        var frames = new Stack<(bool IsObject, HashSet<string>? Keys, string Path, int ArrayIndex)>();
        var initialIsObject = reader.TokenType == JsonTokenType.StartObject;
        frames.Push((
            initialIsObject,
            initialIsObject ? new HashSet<string>(StringComparer.Ordinal) : null,
            boundedRootPath,
            0));
        string? pendingProperty = null;

        while (frames.Count > 0 && reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    var objPath = ResolveBoundedContainerPath(frames, ref pendingProperty, diagnostics.CanAdd);
                    frames.Push((true, new HashSet<string>(StringComparer.Ordinal), objPath, 0));
                    break;
                case JsonTokenType.StartArray:
                    var arrPath = ResolveBoundedContainerPath(frames, ref pendingProperty, diagnostics.CanAdd);
                    frames.Push((false, null, arrPath, 0));
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    frames.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    var propName = ReadPropertyName(ref reader);
                    var current = frames.Peek();
                    if (!current.Keys!.Add(propName))
                    {
                        if (diagnostics.CanAdd)
                        {
                            var boundedPath = AppendBoundedPath(current.Path, propName);
                            diagnostics.Add(
                                boundedPath,
                                PortableSettingsErrorCodes.DuplicateProperty,
                                $"Duplicate property '{boundedPath}' is not permitted.");
                        }
                        else
                        {
                            diagnostics.MarkError();
                        }
                    }

                    pendingProperty = propName;
                    break;
                default:
                    AdvanceScalarValue(frames, ref pendingProperty);
                    break;
            }
        }
    }

    private static string ResolveBoundedContainerPath(
        Stack<(bool IsObject, HashSet<string>? Keys, string Path, int ArrayIndex)> frames,
        ref string? pendingProperty,
        bool buildPath)
    {
        var top = frames.Peek();
        if (top.IsObject)
        {
            var property = pendingProperty ?? string.Empty;
            pendingProperty = null;
            if (!buildPath)
            {
                return top.Path;
            }

            return AppendBoundedPath(top.Path, property);
        }

        var index = top.ArrayIndex;
        frames.Pop();
        frames.Push((false, null, top.Path, checked(index + 1)));
        if (!buildPath)
        {
            return top.Path;
        }

        return AppendBoundedArrayPath(top.Path, index);
    }

    private static void AdvanceScalarValue(
        Stack<(bool IsObject, HashSet<string>? Keys, string Path, int ArrayIndex)> frames,
        ref string? pendingProperty)
    {
        var top = frames.Peek();
        if (top.IsObject)
        {
            pendingProperty = null;
            return;
        }

        frames.Pop();
        frames.Push((false, null, top.Path, checked(top.ArrayIndex + 1)));
    }

    private static string AppendBoundedPath(string parentPath, string segment)
    {
        if (string.IsNullOrEmpty(parentPath))
        {
            return TruncateText(segment, MaxDiagnosticPathLength);
        }

        if (parentPath.Length >= MaxDiagnosticPathLength)
        {
            return parentPath;
        }

        var remaining = MaxDiagnosticPathLength - parentPath.Length - 1;
        if (remaining <= 0)
        {
            return TruncateText(parentPath, MaxDiagnosticPathLength);
        }

        var boundedSegment = TruncateText(segment, remaining);
        return $"{parentPath}.{boundedSegment}";
    }

    private static string AppendBoundedArrayPath(string parentPath, int index)
    {
        if (parentPath.Length >= MaxDiagnosticPathLength)
        {
            return parentPath;
        }

        var suffix = $"[{index}]";
        if (parentPath.Length + suffix.Length <= MaxDiagnosticPathLength)
        {
            return $"{parentPath}{suffix}";
        }

        return TruncateText(parentPath, MaxDiagnosticPathLength);
    }

    private static string TruncateText(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        if (maxLength <= 3)
        {
            return value[..maxLength];
        }

        var prefixLength = maxLength - 3;
        if (prefixLength > 0 && char.IsHighSurrogate(value[prefixLength - 1]))
        {
            prefixLength--;
        }

        return string.Concat(value.AsSpan(0, prefixLength), "...");
    }

    private static SettingsFileResult<PortableSettingsSnapshot> BuildAndValidateSnapshot(
        ParsedRootState state,
        ServerLimits serverLimits,
        DiagnosticCollector diagnostics)
    {
        var errors = diagnostics.Errors;
        if (!state.HasSchemaVersion)
        {
            diagnostics.Add("schemaVersion", PortableSettingsErrorCodes.Required, "schemaVersion is required.");
        }

        if (!state.HasFormat)
        {
            diagnostics.Add("format", PortableSettingsErrorCodes.Required, "format is required.");
        }
        else if (state.Format is not null
            && !string.Equals(state.Format, PortableSettingsConstants.FormatDiscriminator, StringComparison.Ordinal))
        {
            diagnostics.Add(
                "format",
                PortableSettingsErrorCodes.InvalidFormat,
                $"format must equal '{PortableSettingsConstants.FormatDiscriminator}'.");
        }

        var buildErrors = new List<SettingsFileError>();
        var unit = ResolveUnit(state, buildErrors);
        var hasStock = TryResolveRequiredLength(state.HasStockLength, state.StockLength, unit, allowZero: false, "stockLength", buildErrors, out var stockLength);
        var hasBlade = TryResolveRequiredLength(state.HasBladeWidth, state.BladeWidth, unit, allowZero: true, "bladeWidth", buildErrors, out var bladeWidth);
        var hasStartTrim = TryResolveOptionalLength(state.HasStartTrim, state.StartTrim, unit, "startTrim", buildErrors, out var startTrim);
        var hasEndTrim = TryResolveOptionalLength(state.HasEndTrim, state.EndTrim, unit, "endTrim", buildErrors, out var endTrim);
        var hasRemnant = TryResolveRequiredLength(state.HasMinReusableRemnant, state.MinReusableRemnant, unit, allowZero: true, "minReusableRemnant", buildErrors, out var minReusableRemnant);

        var hasKerfMode = TryResolveRequiredEnum(state.HasKerfAccountingMode, state.KerfAccountingMode, "kerfAccountingMode", buildErrors, out KerfAccountingMode kerfMode);
        var hasBoundary = TryResolveOptionalEnum(state.HasActualCutBoundaryPolicy, state.ActualCutBoundaryPolicy, ActualCutBoundaryPolicy.RequireFullKerf, "actualCutBoundaryPolicy", buildErrors, out var boundaryPolicy);
        var hasObjective = TryResolveOptionalEnum(state.HasObjective, state.Objective, OptimizationObjective.BarsThenWaste, "objective", buildErrors, out var objective);

        var requestedLimits = ResolveRequestedLimits(state, serverLimits, buildErrors);

        foreach (var buildError in buildErrors)
        {
            diagnostics.Add(buildError.Field, buildError.Code, buildError.Message);
        }

        if (hasKerfMode && hasBoundary
            && kerfMode == KerfAccountingMode.ConservativePerPiece
            && boundaryPolicy == ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd)
        {
            diagnostics.Add(
                "actualCutBoundaryPolicy",
                PortableSettingsErrorCodes.IncompatiblePolicy,
                "AllowPartialKerfAtStockEnd is incompatible with ConservativePerPiece accounting.");
        }

        if (unit is not null && hasStock && hasBlade && hasStartTrim && hasEndTrim && hasRemnant && hasKerfMode && hasBoundary && hasObjective)
        {
            var settings = new CuttingSettings(
                unit,
                stockLength,
                bladeWidth,
                kerfMode,
                minReusableRemnant,
                startTrim,
                endTrim,
                boundaryPolicy,
                objective);

            var domainErrors = new List<SettingsFileError>();
            PortableSettingsValidator.ValidateSettings(settings, domainErrors);
            foreach (var domainError in domainErrors)
            {
                if (!errors.Any(existing =>
                    string.Equals(existing.Field, domainError.Field, StringComparison.Ordinal)
                    && string.Equals(existing.Code, domainError.Code, StringComparison.Ordinal)))
                {
                    diagnostics.Add(domainError.Field, domainError.Code, domainError.Message);
                }
            }

            if (!diagnostics.HasErrors && errors.Count == 0)
            {
                return SettingsFileResult<PortableSettingsSnapshot>.Success(
                    new PortableSettingsSnapshot(settings, requestedLimits));
            }
        }

        return SettingsFileResult<PortableSettingsSnapshot>.Failure(errors);
    }

    private static LengthUnit? ResolveUnit(ParsedRootState state, List<SettingsFileError> errors)
    {
        if (!state.HasUnit)
        {
            errors.Add(new SettingsFileError("unit", PortableSettingsErrorCodes.Required, "unit is required."));
            return null;
        }

        if (state.Unit is null)
        {
            return null;
        }

        return state.Unit switch
        {
            "mm" => LengthUnit.Millimeter,
            "cm" => LengthUnit.Centimeter,
            "m" => LengthUnit.Meter,
            _ => AddUnsupportedUnitError(state.Unit, errors)
        };
    }

    private static LengthUnit? AddUnsupportedUnitError(string unitText, List<SettingsFileError> errors)
    {
        errors.Add(new SettingsFileError(
            "unit",
            PortableSettingsErrorCodes.UnsupportedEnumValue,
            $"Unsupported unit '{unitText}'. Expected 'mm', 'cm', or 'm'."));
        return null;
    }

    private static bool TryResolveRequiredLength(
        bool wasPresent,
        string? text,
        LengthUnit? unit,
        bool allowZero,
        string field,
        List<SettingsFileError> errors,
        out Length value)
    {
        value = default;
        if (!wasPresent)
        {
            errors.Add(new SettingsFileError(field, PortableSettingsErrorCodes.Required, $"{field} is required."));
            return false;
        }

        if (text is null || unit is null)
        {
            return false;
        }

        return TryParseLengthText(text, unit, allowZero, field, errors, out value);
    }

    private static bool TryResolveOptionalLength(
        bool wasPresent,
        string? text,
        LengthUnit? unit,
        string field,
        List<SettingsFileError> errors,
        out Length value)
    {
        value = default;
        if (!wasPresent)
        {
            if (unit is null)
            {
                return false;
            }

            value = LengthOperations.FromInternalUnits(0, unit, allowZero: true);
            return true;
        }

        if (text is null || unit is null)
        {
            return false;
        }

        return TryParseLengthText(text, unit, allowZero: true, field, errors, out value);
    }

    private static bool TryParseLengthText(
        string text,
        LengthUnit unit,
        bool allowZero,
        string field,
        List<SettingsFileError> errors,
        out Length value)
    {
        value = default;
        try
        {
            value = LengthOperations.Parse(text, unit, allowZero);
            return true;
        }
        catch (FormatException ex)
        {
            var isPrecision = ex.Message.Contains("fractional", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("grid", StringComparison.OrdinalIgnoreCase);
            var code = isPrecision
                ? PortableSettingsErrorCodes.InvalidLengthPrecision
                : PortableSettingsErrorCodes.InvalidFormat;
            errors.Add(new SettingsFileError(field, code, ex.Message));
            return false;
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
        {
            var message = allowZero
                ? "Length must be between 0 and 10 km inclusive."
                : "Length must be greater than 0 and at most 10 km.";
            errors.Add(new SettingsFileError(field, PortableSettingsErrorCodes.OutOfRange, message));
            return false;
        }
    }

    private static bool TryResolveRequiredEnum<TEnum>(
        bool wasPresent,
        string? text,
        string field,
        List<SettingsFileError> errors,
        out TEnum value)
        where TEnum : struct, Enum
    {
        value = default;
        if (!wasPresent)
        {
            errors.Add(new SettingsFileError(field, PortableSettingsErrorCodes.Required, $"{field} is required."));
            return false;
        }

        if (text is null)
        {
            return false;
        }

        return TryParseStrictEnum(text, field, errors, out value);
    }

    private static bool TryResolveOptionalEnum<TEnum>(
        bool wasPresent,
        string? text,
        TEnum defaultValue,
        string field,
        List<SettingsFileError> errors,
        out TEnum value)
        where TEnum : struct, Enum
    {
        if (!wasPresent)
        {
            value = defaultValue;
            return true;
        }

        value = default;
        if (text is null)
        {
            return false;
        }

        return TryParseStrictEnum(text, field, errors, out value);
    }

    private static bool TryParseStrictEnum<TEnum>(
        string text,
        string field,
        List<SettingsFileError> errors,
        out TEnum value)
        where TEnum : struct, Enum
    {
        value = default;
        if (text.Length == 0
            || text[0] is (>= '0' and <= '9') or '-' or '+'
            || !Enum.TryParse(text, ignoreCase: false, out value)
            || !Enum.IsDefined(value)
            || !string.Equals(value.ToString(), text, StringComparison.Ordinal))
        {
            errors.Add(new SettingsFileError(
                field,
                PortableSettingsErrorCodes.UnsupportedEnumValue,
                $"Unsupported value '{text}' for '{field}'."));
            return false;
        }

        return true;
    }

    private static RequestedExecutionLimits? ResolveRequestedLimits(
        ParsedRootState state,
        ServerLimits serverLimits,
        List<SettingsFileError> errors)
    {
        if (!state.HasRequestedLimits)
        {
            return null;
        }

        if (!state.HasCandidateEvaluations)
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.candidateEvaluations",
                PortableSettingsErrorCodes.Required,
                "candidateEvaluations is required when requestedLimits is present."));
        }

        TimeSpan parsedTime = default;
        var hasValidTime = false;
        if (!state.HasExecutionTime)
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.executionTime",
                PortableSettingsErrorCodes.Required,
                "executionTime is required when requestedLimits is present."));
        }
        else if (state.ExecutionTimeText is not null)
        {
            hasValidTime = TryParseExecutionTime(state.ExecutionTimeText, errors, out parsedTime);
        }

        if (state.CandidateEvaluations.HasValue && state.CandidateEvaluations.Value <= 0)
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.candidateEvaluations",
                PortableSettingsErrorCodes.OutOfRange,
                "Candidate evaluations must be positive."));
        }
        else if (state.CandidateEvaluations.HasValue
            && state.CandidateEvaluations.Value > serverLimits.MaximumCandidateEvaluations)
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.candidateEvaluations",
                PortableSettingsErrorCodes.LimitExceeded,
                $"Candidate evaluations must be between 1 and {serverLimits.MaximumCandidateEvaluations}."));
        }

        if (hasValidTime)
        {
            if (parsedTime <= TimeSpan.Zero)
            {
                errors.Add(new SettingsFileError(
                    "requestedLimits.executionTime",
                    PortableSettingsErrorCodes.OutOfRange,
                    "Execution time must be positive."));
            }
            else if (parsedTime > serverLimits.MaximumExecutionTime)
            {
                errors.Add(new SettingsFileError(
                    "requestedLimits.executionTime",
                    PortableSettingsErrorCodes.LimitExceeded,
                    $"Execution time must be positive and at most {serverLimits.MaximumExecutionTime:c}."));
            }
        }

        if (!state.CandidateEvaluations.HasValue || !hasValidTime)
        {
            return null;
        }

        var limits = new RequestedExecutionLimits(state.CandidateEvaluations.Value, parsedTime);
        if (limits.CandidateEvaluations <= 0
            || limits.CandidateEvaluations > serverLimits.MaximumCandidateEvaluations
            || limits.ExecutionTime <= TimeSpan.Zero
            || limits.ExecutionTime > serverLimits.MaximumExecutionTime)
        {
            return null;
        }

        return limits;
    }

    private static bool TryParseExecutionTime(
        string text,
        List<SettingsFileError> errors,
        out TimeSpan time)
    {
        time = default;
        if (!ExecutionTimePattern.IsMatch(text)
            || !TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out time))
        {
            errors.Add(new SettingsFileError(
                "requestedLimits.executionTime",
                PortableSettingsErrorCodes.InvalidFormat,
                "executionTime must use unsigned invariant '[d.]hh:mm:ss[.fffffff]' format without whitespace."));
            return false;
        }

        return true;
    }

    private static bool IsStrictIntegerToken(ReadOnlySpan<byte> token)
    {
        if (token.IsEmpty)
        {
            return false;
        }

        var index = token[0] == (byte)'-' ? 1 : 0;
        if (index >= token.Length)
        {
            return false;
        }

        for (var i = index; i < token.Length; i++)
        {
            if (token[i] is < (byte)'0' or > (byte)'9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseInt32FromToken(ReadOnlySpan<byte> token, out int value)
    {
        var text = Encoding.ASCII.GetString(token);
        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseInt64FromToken(ReadOnlySpan<byte> token, out long value)
    {
        var text = Encoding.ASCII.GetString(token);
        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static string FormatLengthInUnit(Length length, LengthUnit unit)
    {
        return LengthOperations.Format(LengthOperations.WithDisplayUnit(length, unit));
    }

    private sealed class DiagnosticCollector
    {
        private readonly List<SettingsFileError> _errors = new();
        private int _totalChars;
        private bool _hasErrors;
        private bool _budgetExhausted;

        public List<SettingsFileError> Errors
        {
            get
            {
                return _errors;
            }
        }

        public bool HasErrors
        {
            get
            {
                return _hasErrors;
            }
        }

        public bool CanAdd
        {
            get
            {
                return !_budgetExhausted && _errors.Count < MaxDiagnostics && _totalChars < MaxTotalDiagnosticChars;
            }
        }

        public void MarkError()
        {
            _hasErrors = true;
        }

        public void Add(string field, string code, string message)
        {
            _hasErrors = true;
            if (!CanAdd)
            {
                _budgetExhausted = true;
                return;
            }

            var boundedField = TruncateText(field, MaxDiagnosticPathLength);
            var boundedMessage = TruncateText(message, MaxDiagnosticMessageLength);
            var entryChars = checked(boundedField.Length + code.Length + boundedMessage.Length);
            if (_errors.Count > 0 && _totalChars + entryChars > MaxTotalDiagnosticChars)
            {
                _budgetExhausted = true;
                return;
            }

            _errors.Add(new SettingsFileError(boundedField, code, boundedMessage));
            _totalChars += entryChars;
        }
    }

    private sealed class ParsedRootState
    {
        public bool HasSchemaVersion { get; set; }
        public bool HasFormat { get; set; }
        public string? Format { get; set; }
        public bool HasUnit { get; set; }
        public string? Unit { get; set; }
        public bool HasStockLength { get; set; }
        public string? StockLength { get; set; }
        public bool HasBladeWidth { get; set; }
        public string? BladeWidth { get; set; }
        public bool HasKerfAccountingMode { get; set; }
        public string? KerfAccountingMode { get; set; }
        public bool HasActualCutBoundaryPolicy { get; set; }
        public string? ActualCutBoundaryPolicy { get; set; }
        public bool HasStartTrim { get; set; }
        public string? StartTrim { get; set; }
        public bool HasEndTrim { get; set; }
        public string? EndTrim { get; set; }
        public bool HasMinReusableRemnant { get; set; }
        public string? MinReusableRemnant { get; set; }
        public bool HasObjective { get; set; }
        public string? Objective { get; set; }
        public bool HasRequestedLimits { get; set; }
        public bool HasCandidateEvaluations { get; set; }
        public long? CandidateEvaluations { get; set; }
        public bool HasExecutionTime { get; set; }
        public string? ExecutionTimeText { get; set; }
    }
}
