using System.Buffers.Text;
using System.Globalization;
using System.Text;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Shared.Contracts.V1;

namespace CuttingOptimizer.Web.Contracts.V1;

/// <summary>Encodes, decodes, and strictly validates bounded paging parameters and opaque cursors.</summary>
public static class PagingCursorCodec
{
    private const string CursorVersion = "v1";
    private const int MaxCursorTokenLength = 128;

    public static string Encode(JobListCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (cursor.CreatedAtUtc.Kind != DateTimeKind.Utc) { throw new ArgumentException("Cursor timestamp must be UTC.", nameof(cursor)); }
        if (cursor.JobId == Guid.Empty) { throw new ArgumentException("Cursor job identifier must not be empty.", nameof(cursor)); }
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{CursorVersion}|{cursor.CreatedAtUtc:O}|{cursor.JobId:D}"));
    }

    public static bool TryDecode(string? token, out JobListCursor? cursor, out ApiProblemDetails? error)
    {
        cursor = null;
        if (token is null) { error = null; return true; }
        if (token.Length == 0 || token.Length > MaxCursorTokenLength) { error = CreateCursorError("Cursor token is malformed."); return false; }
        foreach (var ch in token)
        {
            if (ch is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            { error = CreateCursorError("Cursor token is malformed."); return false; }
        }

        Span<byte> buffer = stackalloc byte[MaxCursorTokenLength];
        if (!Base64Url.TryDecodeFromChars(token, buffer, out var written)) { error = CreateCursorError("Cursor token is malformed."); return false; }

        var parts = Encoding.UTF8.GetString(buffer[..written]).Split('|');
        if (parts.Length != 3 || !string.Equals(parts[0], CursorVersion, StringComparison.Ordinal) ||
            !DateTime.TryParseExact(parts[1], "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAtUtc) ||
            createdAtUtc.Kind != DateTimeKind.Utc || !Guid.TryParseExact(parts[2], "D", out var jobId) || jobId == Guid.Empty)
        {
            error = CreateCursorError("Cursor token is invalid or unsupported."); return false;
        }

        cursor = new JobListCursor(createdAtUtc, jobId); error = null; return true;
    }

    public static bool ValidatePageSize(int? pageSize, out int effectivePageSize, out ApiProblemDetails? error)
    {
        if (!pageSize.HasValue) { effectivePageSize = ApiContractConstants.DefaultPageSize; error = null; return true; }
        if (pageSize.Value < 1 || pageSize.Value > ApiContractConstants.MaxPageSize)
        {
            effectivePageSize = 0;
            var msg = $"Page size must be between 1 and {ApiContractConstants.MaxPageSize}.";
            error = JobResponseMapper.CreateProblem(400, ApiContractConstants.ErrorCodes.InvalidPageSize, "Invalid page size", msg,
                [new ApiFieldError("pageSize", ApiContractConstants.FieldErrorCodes.OutOfRange, msg)]);
            return false;
        }
        effectivePageSize = pageSize.Value; error = null; return true;
    }

    private static ApiProblemDetails CreateCursorError(string message)
    {
        return JobResponseMapper.CreateProblem(400, ApiContractConstants.ErrorCodes.InvalidCursor, "Invalid paging cursor", message,
            [new ApiFieldError("cursor", ApiContractConstants.FieldErrorCodes.InvalidFormat, message)]);
    }
}
