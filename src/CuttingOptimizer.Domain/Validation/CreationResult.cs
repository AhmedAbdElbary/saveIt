namespace CuttingOptimizer.Domain.Validation;

public sealed class CreationResult<T> where T : class
{
    private CreationResult(T? value, IReadOnlyList<ValidationError> errors)
    {
        Value = value;
        Errors = errors;
    }

    public T? Value { get; }
    public IReadOnlyList<ValidationError> Errors { get; }
    public bool IsSuccess => Value is not null;

    public static CreationResult<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(value, Array.AsReadOnly(Array.Empty<ValidationError>()));
    }

    public static CreationResult<T> Failure(IEnumerable<ValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var snapshot = errors.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(error => error is null))
        {
            throw new ArgumentException("Failure requires non-null validation errors.", nameof(errors));
        }

        return new(null, Array.AsReadOnly(snapshot));
    }
}
