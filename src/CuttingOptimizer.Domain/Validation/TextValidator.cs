using System.Buffers;
using System.Text;

namespace CuttingOptimizer.Domain.Validation;

public abstract class TextValidator
{
    protected abstract int MaximumScalarCount { get; }
    protected virtual string Normalize(string value) => value;
    protected virtual bool IsAllowed(Rune scalar) => true;

    public CreationResult<string> Validate(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Failure(field, "A nonblank value is required.");
        }

        var normalized = Normalize(value);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Failure(field, "A nonblank value is required.");
        }

        var remaining = normalized.AsSpan();
        var count = 0;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var scalar, out var consumed) != OperationStatus.Done)
            {
                return Failure(field, "The value must contain valid Unicode scalar values.");
            }

            if (++count > MaximumScalarCount)
            {
                return Failure(field, $"The value must not exceed {MaximumScalarCount} Unicode scalar values.");
            }

            if (!IsAllowed(scalar))
            {
                return Failure(field, "The value contains a character that is not permitted.");
            }

            remaining = remaining[consumed..];
        }

        return CreationResult<string>.Success(normalized);
    }

    private static CreationResult<string> Failure(string field, string reason) =>
        CreationResult<string>.Failure([new ValidationError(field, reason)]);
}
