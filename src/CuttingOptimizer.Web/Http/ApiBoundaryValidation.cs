using System.Buffers;
using System.Text.Json;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Shared.Contracts.V1;
using CuttingOptimizer.Web.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>Outcome of validating size, strict JSON, or semantics at HTTP and non-HTTP boundaries.</summary>
public sealed record BoundaryValidationResult<T>(T? Value, ApiProblemDetails? Error)
{
    public bool IsSuccess { get { return Value is not null && Error is null; } }
}

/// <summary>Reusable boundary validation enforcing the 1 MiB cap, strict JSON, limits, and trusted ownership.</summary>
public sealed class ApiBoundaryValidation
{
    private readonly ServerLimits _serverLimits;
    private readonly TrustedOwnerContext _trustedOwner;

    public ApiBoundaryValidation(ServerLimits serverLimits, TrustedOwnerContext trustedOwner)
    {
        _serverLimits = serverLimits ?? throw new ArgumentNullException(nameof(serverLimits));
        _trustedOwner = trustedOwner ?? throw new ArgumentNullException(nameof(trustedOwner));
    }

    public TrustedOwnerContext TrustedOwner { get { return _trustedOwner; } }

    public ApiProblemDetails? ValidateByteLimit(long byteCount)
    {
        return byteCount > ApiContractConstants.MaxRequestBodyBytes
            ? ApiProblemDetailsMapper.CreatePayloadTooLarge()
            : null;
    }

    public async Task<BoundaryValidationResult<byte[]>> ReadBoundedUtf8Async(
        Stream stream, long? declaredContentLength = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (declaredContentLength.HasValue && ValidateByteLimit(declaredContentLength.Value) is { } headerError) { return new(null, headerError); }
        if (stream.CanSeek)
        {
            try
            {
                var remainingBytes = Math.Max(0, stream.Length - stream.Position);
                if (ValidateByteLimit(remainingBytes) is { } lengthError) { return new(null, lengthError); }
            }
            catch (NotSupportedException) { }
        }

        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16_384);
        try
        {
            while (true)
            {
                var toRead = Math.Min(chunk.Length, ApiContractConstants.MaxRequestBodyBytes - (int)buffer.Length + 1);
                var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken);
                if (read == 0) { break; }
                if (buffer.Length + read > ApiContractConstants.MaxRequestBodyBytes) { return new(null, ApiProblemDetailsMapper.CreatePayloadTooLarge()); }
                buffer.Write(chunk, 0, read);
            }

            return new(buffer.ToArray(), null);
        }
        finally { ArrayPool<byte>.Shared.Return(chunk); }
    }

    public BoundaryValidationResult<T> ValidateStrictJson<T>(ReadOnlySpan<byte> utf8Json) where T : class
    {
        if (ValidateByteLimit(utf8Json.Length) is { } sizeError) { return new(null, sizeError); }
        if (utf8Json.IsEmpty) { return new(null, InvalidJson("Request body must not be empty.")); }
        try
        {
            if (FindDuplicateOrInvalidProperty(utf8Json, out var scanError)) { return new(null, scanError); }
            var value = JsonSerializer.Deserialize<T>(utf8Json, ApiJsonSerialization.StrictOptions);
            return value is null ? new(null, InvalidJson("Request body must be a JSON object.")) : new(value, null);
        }
        catch (JsonException ex)
        {
            var path = NormalizeJsonExceptionPath(ex.Path);
            var isUnknown = ex.Message.Contains("could not be mapped", StringComparison.OrdinalIgnoreCase);
            var code = isUnknown ? ApiContractConstants.FieldErrorCodes.UnknownProperty : ApiContractConstants.FieldErrorCodes.InvalidFormat;
            var message = isUnknown ? "Unknown JSON property is not permitted." : "JSON value is invalid for this field.";
            var errors = string.IsNullOrEmpty(path) ? Array.Empty<ApiFieldError>() : new[] { new ApiFieldError(path, code, message) };
            return new(null, InvalidJson("Request payload failed strict JSON parsing.", errors));
        }
    }

    public JobSubmissionMappingResult ValidateJobSubmission(
        ReadOnlySpan<byte> utf8Json, string? idempotencyKey, Guid jobId, DateTime submittedAtUtc)
    {
        if (ValidateByteLimit(utf8Json.Length) is { } sizeError) { return new(null, null, sizeError); }
        return JobRequestMapper.ValidateAndMapSubmissionJson(
            utf8Json, idempotencyKey, jobId, _trustedOwner.OwnerId, submittedAtUtc, _serverLimits);
    }

    public async Task<JobSubmissionMappingResult> ValidateJobSubmissionStreamAsync(
        Stream stream, string? idempotencyKey, Guid jobId, DateTime submittedAtUtc,
        long? declaredContentLength = null, CancellationToken cancellationToken = default)
    {
        var readResult = await ReadBoundedUtf8Async(stream, declaredContentLength, cancellationToken);
        return readResult.IsSuccess
            ? ValidateJobSubmission(readResult.Value!, idempotencyKey, jobId, submittedAtUtc)
            : new(null, null, readResult.Error);
    }

    public bool TryParseJobId(string? rawJobId, out Guid jobId, out ApiProblemDetails? error)
    {
        if (!Guid.TryParseExact(rawJobId, "D", out jobId) || jobId == Guid.Empty)
        {
            jobId = Guid.Empty;
            const string message = "Job identifier must be a non-empty UUID.";
            error = ApiProblemDetailsMapper.Create(StatusCodes.Status400BadRequest, ApiContractConstants.ErrorCodes.InvalidJobId,
                "Invalid job ID", message, [new ApiFieldError("id", ApiContractConstants.FieldErrorCodes.InvalidFormat, message)]);
            return false;
        }

        error = null;
        return true;
    }

    private static bool FindDuplicateOrInvalidProperty(ReadOnlySpan<byte> utf8Json, out ApiProblemDetails? error)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 32 });
        var frames = new Stack<(bool IsObject, HashSet<string>? Keys, string Path, int ArrayIndex)>();
        string? pendingProperty = null;
        var rootChecked = false;
        while (reader.Read())
        {
            if (!rootChecked)
            {
                rootChecked = true;
                if (reader.TokenType != JsonTokenType.StartObject) { error = InvalidJson("Request body must be a JSON object."); return true; }
            }

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    frames.Push((true, new HashSet<string>(StringComparer.Ordinal), ResolveChildPath(frames, ref pendingProperty), 0));
                    break;
                case JsonTokenType.StartArray:
                    frames.Push((false, null, ResolveChildPath(frames, ref pendingProperty), 0));
                    break;
                case JsonTokenType.EndObject or JsonTokenType.EndArray:
                    frames.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    string name;
                    try { name = reader.GetString() ?? string.Empty; }
                    catch (InvalidOperationException) { error = InvalidJson("Request payload contains invalid Unicode text."); return true; }
                    var current = frames.Peek();
                    var propPath = string.IsNullOrEmpty(current.Path) ? name : $"{current.Path}.{name}";
                    if (!current.Keys!.Add(name))
                    {
                        error = InvalidJson("Duplicate JSON properties are not permitted.",
                            [new ApiFieldError(propPath, ApiContractConstants.FieldErrorCodes.DuplicateProperty, "Duplicate JSON property is not permitted.")]);
                        return true;
                    }
                    pendingProperty = name;
                    break;
                default:
                    ResolveChildPath(frames, ref pendingProperty);
                    break;
            }
        }

        error = null;
        return false;
    }

    private static string ResolveChildPath(
        Stack<(bool IsObject, HashSet<string>? Keys, string Path, int ArrayIndex)> frames, ref string? pendingProperty)
    {
        if (frames.Count == 0) { return string.Empty; }
        var top = frames.Peek();
        if (top.IsObject)
        {
            var prop = pendingProperty ?? string.Empty;
            pendingProperty = null;
            return string.IsNullOrEmpty(top.Path) ? prop : $"{top.Path}.{prop}";
        }

        frames.Pop();
        frames.Push((false, null, top.Path, checked(top.ArrayIndex + 1)));
        return $"{top.Path}[{top.ArrayIndex}]";
    }

    private static string NormalizeJsonExceptionPath(string? exPath)
    {
        if (string.IsNullOrEmpty(exPath) || exPath == "$") { return string.Empty; }
        return exPath.StartsWith("$.", StringComparison.Ordinal) ? exPath[2..] : exPath.TrimStart('$');
    }

    private static ApiProblemDetails InvalidJson(string detail, IReadOnlyList<ApiFieldError>? errors = null)
    {
        return ApiProblemDetailsMapper.Create(StatusCodes.Status400BadRequest, ApiContractConstants.ErrorCodes.InvalidJson,
            "Invalid JSON", detail, errors);
    }
}
