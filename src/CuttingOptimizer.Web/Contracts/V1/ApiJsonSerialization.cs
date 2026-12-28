using System.Text.Json;
using System.Text.Json.Serialization;
using CuttingOptimizer.Shared.Contracts.V1;

namespace CuttingOptimizer.Web.Contracts.V1;

/// <summary>Strict v1 JSON serialization rejecting unknown properties, duplicate properties, and comments.</summary>
public static class ApiJsonSerialization
{
    public static JsonSerializerOptions StrictOptions { get; } = new()
    {
        PropertyNameCaseInsensitive = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow, MaxDepth = 32
    };

    private static readonly HashSet<string> NonNullOptionalSettingNames = new(StringComparer.Ordinal)
    {
        "startTrim", "endTrim", "actualCutBoundaryPolicy", "objective"
    };

    /// <summary>Deserializes a submission payload while enforcing duplicate-key and strict schema rules.</summary>
    public static bool TryDeserializeSubmitJobRequest(ReadOnlySpan<byte> utf8Json, out SubmitJobRequest? request, out ApiProblemDetails? error)
    {
        return TryDeserializeStrict(utf8Json, out request, out error);
    }

    /// <summary>Deserializes a preview payload while enforcing duplicate-key and strict schema rules.</summary>
    public static bool TryDeserializePreviewRequest(ReadOnlySpan<byte> utf8Json, out PreviewRequest? request, out ApiProblemDetails? error)
    {
        return TryDeserializeStrict(utf8Json, out request, out error);
    }

    public static string Serialize<T>(T value) { return JsonSerializer.Serialize(value, StrictOptions); }

    private static bool TryDeserializeStrict<T>(ReadOnlySpan<byte> utf8Json, out T? value, out ApiProblemDetails? error) where T : class
    {
        value = null;
        if (utf8Json.IsEmpty)
        {
            error = InvalidJson("Request body must not be empty.");
            return false;
        }

        try
        {
            if (ScanForDuplicateOrNullProperties(utf8Json, out error))
            {
                return false;
            }

            value = JsonSerializer.Deserialize<T>(utf8Json, StrictOptions);
            if (value is null)
            {
                error = InvalidJson("Request body must be a JSON object.");
                return false;
            }

            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            var path = string.IsNullOrEmpty(ex.Path) || ex.Path == "$"
                ? string.Empty
                : (ex.Path.StartsWith("$.", StringComparison.Ordinal) ? ex.Path[2..] : ex.Path.TrimStart('$'));
            var isUnknown = ex.Message.Contains("could not be mapped", StringComparison.OrdinalIgnoreCase);
            var code = isUnknown ? ApiContractConstants.FieldErrorCodes.UnknownProperty : ApiContractConstants.FieldErrorCodes.InvalidFormat;
            error = InvalidJson(
                "Request payload failed strict JSON parsing.",
                string.IsNullOrEmpty(path)
                    ? Array.Empty<ApiFieldError>()
                    : [new ApiFieldError(path, code, isUnknown ? "Unknown JSON property is not permitted." : "JSON value is invalid for this field.")]);
            return false;
        }
    }

    private static bool ScanForDuplicateOrNullProperties(ReadOnlySpan<byte> utf8Json, out ApiProblemDetails? error)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 32 });
        var frames = new Stack<(bool IsObject, bool IsSettingsObject, HashSet<string>? Keys, string Path, int ArrayIndex)>();
        string? pendingProperty = null;
        var rootChecked = false;
        while (reader.Read())
        {
            if (!rootChecked) { rootChecked = true; if (reader.TokenType != JsonTokenType.StartObject) { error = InvalidJson("Request body must be a JSON object."); return true; } }
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    var isSettingsObject = frames.Count == 1 && frames.Peek().IsObject && string.Equals(pendingProperty, "settings", StringComparison.Ordinal);
                    frames.Push((true, isSettingsObject, new HashSet<string>(StringComparer.Ordinal), ResolveChildPath(frames, ref pendingProperty), 0));
                    break;
                case JsonTokenType.StartArray: frames.Push((false, false, null, ResolveChildPath(frames, ref pendingProperty), 0)); break;
                case JsonTokenType.EndObject or JsonTokenType.EndArray: frames.Pop(); break;
                case JsonTokenType.PropertyName:
                    string name;
                    try { name = reader.GetString() ?? string.Empty; }
                    catch (InvalidOperationException) { error = InvalidJson("Request payload contains invalid Unicode text."); return true; }
                    var current = frames.Peek();
                    var propPath = string.IsNullOrEmpty(current.Path) ? name : $"{current.Path}.{name}";
                    if (!current.Keys!.Add(name)) { error = InvalidJson("Duplicate JSON properties are not permitted.", [new ApiFieldError(propPath, ApiContractConstants.FieldErrorCodes.DuplicateProperty, "Duplicate JSON property is not permitted.")]); return true; }
                    pendingProperty = name; break;
                case JsonTokenType.Null:
                    var isOptionalSettingNull = frames.Count == 2 && frames.Peek().IsSettingsObject && pendingProperty is not null && NonNullOptionalSettingNames.Contains(pendingProperty);
                    var nullPath = ResolveChildPath(frames, ref pendingProperty);
                    if (isOptionalSettingNull)
                    {
                        error = JobResponseMapper.CreateProblem(400, ApiContractConstants.ErrorCodes.ValidationFailed, "Validation failed",
                            "Explicit null is not permitted for optional scalar settings.", [new ApiFieldError(nullPath, ApiContractConstants.FieldErrorCodes.InvalidFormat, "Explicit null is not permitted; omit the property to use its default.")]);
                        return true;
                    }
                    break;
                default: ResolveChildPath(frames, ref pendingProperty); break;
            }
        }
        error = null; return false;
    }

    private static string ResolveChildPath(Stack<(bool IsObject, bool IsSettingsObject, HashSet<string>? Keys, string Path, int ArrayIndex)> frames, ref string? pendingProperty)
    {
        if (frames.Count == 0) { return string.Empty; }
        var top = frames.Peek();
        if (top.IsObject) { var prop = pendingProperty ?? string.Empty; pendingProperty = null; return string.IsNullOrEmpty(top.Path) ? prop : $"{top.Path}.{prop}"; }
        frames.Pop(); frames.Push((false, false, null, top.Path, checked(top.ArrayIndex + 1)));
        return $"{top.Path}[{top.ArrayIndex}]";
    }

    private static ApiProblemDetails InvalidJson(string detail, IReadOnlyList<ApiFieldError>? errors = null)
    {
        return JobResponseMapper.CreateProblem(400, ApiContractConstants.ErrorCodes.InvalidJson, "Invalid JSON", detail, errors);
    }
}
