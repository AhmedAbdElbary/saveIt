namespace CuttingOptimizer.Domain;

public readonly partial record struct Length
{
    /// <summary>Stored length value, with 1,600 internal values per millimeter.</summary>
    public long InternalValue { get; internal init; }

    /// <summary>Presentation unit; this metadata does not affect physical equality.</summary>
    public LengthUnit? DisplayUnit { get; internal init; }
}
