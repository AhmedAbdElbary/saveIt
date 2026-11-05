namespace CuttingOptimizer.Domain.Validation;

/// <summary>Contains either a non-null value or an immutable, nonempty validation-error snapshot.</summary>
public sealed class CreationResult<T> where T : class
{
    private CreationResult(T? value, IReadOnlyList<ValidationError> errors)
    {
        Value = value;
        Errors = errors;
    }

    /// <summary>Created value on success; null when validation failed.</summary>
    public T? Value { get; }

    /// <summary>Validation notifications; empty only for successful creation.</summary>
    public IReadOnlyList<ValidationError> Errors { get; }

    /// <summary>Indicates successful creation, not cutting feasibility or solver completion.</summary>
    public bool IsSuccess
    {
        get
        {
            return Value is not null;
        }
    }

    /// <summary>Creates a successful result without validation notifications.</summary>
    public static CreationResult<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(value, Array.AsReadOnly(Array.Empty<ValidationError>()));
    }

    /// <summary>Copies non-null failure notifications so later source mutations cannot change the result.</summary>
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
