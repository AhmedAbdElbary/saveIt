using System.Buffers;
using System.Net.Http.Headers;
using CuttingOptimizer.Shared.Contracts.V1;

namespace CuttingOptimizer.Web.Http;

/// <summary>Shared bounded UTF-8 JSON body reader usable with or without trusted job ownership context.</summary>
internal static class ApiV1JsonBodyReader
{
    public static ApiProblemDetails? ValidateByteLimit(long byteCount)
    {
        if (byteCount > ApiContractConstants.MaxRequestBodyBytes)
        {
            return ApiProblemDetailsMapper.CreatePayloadTooLarge();
        }

        return null;
    }

    public static async Task<BoundaryValidationResult<byte[]>> ReadBoundedUtf8Async(
        Stream stream, long? declaredContentLength = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (declaredContentLength.HasValue && ValidateByteLimit(declaredContentLength.Value) is { } headerError)
        {
            return new(null, headerError);
        }

        if (stream.CanSeek)
        {
            try
            {
                var remainingBytes = Math.Max(0, stream.Length - stream.Position);
                if (ValidateByteLimit(remainingBytes) is { } lengthError)
                {
                    return new(null, lengthError);
                }
            }
            catch (NotSupportedException)
            {
            }
        }

        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16_384);
        try
        {
            while (true)
            {
                var toRead = Math.Min(chunk.Length, ApiContractConstants.MaxRequestBodyBytes - (int)buffer.Length + 1);
                var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                if (buffer.Length + read > ApiContractConstants.MaxRequestBodyBytes)
                {
                    return new(null, ApiProblemDetailsMapper.CreatePayloadTooLarge());
                }

                buffer.Write(chunk, 0, read);
            }

            return new(buffer.ToArray(), null);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    public static async Task<BoundaryValidationResult<byte[]>> ReadJsonBodyAsync(
        HttpContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ValidateByteLimit(context.Request.ContentLength ?? 0) is { } sizeError)
        {
            return new(null, ApiProblemDetailsMapper.WithRequestContext(sizeError, context));
        }

        if (!IsJsonOrAbsentContentType(context.Request.ContentType))
        {
            var mediaError = ApiProblemDetailsMapper.FromStatusCode(StatusCodes.Status415UnsupportedMediaType, context.Request.Path.Value);
            return new(null, ApiProblemDetailsMapper.WithRequestContext(mediaError, context));
        }

        var readResult = await ReadBoundedUtf8Async(context.Request.Body, context.Request.ContentLength, cancellationToken);
        if (readResult.IsSuccess)
        {
            return readResult;
        }

        return new(null, ApiProblemDetailsMapper.WithRequestContext(readResult.Error!, context));
    }

    private static bool IsJsonOrAbsentContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return true;
        }

        if (!MediaTypeHeaderValue.TryParse(contentType, out var parsed) || parsed.MediaType is null)
        {
            return false;
        }

        return string.Equals(parsed.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)
            || parsed.MediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }
}
