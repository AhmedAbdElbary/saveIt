namespace CuttingOptimizer.Domain;

/// <summary>A supported length unit with exact internal scaling and input precision.</summary>
public sealed class LengthUnit : MeasurementUnit
{
    /// <summary>One millimeter is 1,600 stored values; accepts up to six fractional digits.</summary>
    public static LengthUnit Millimeter { get; } = new("Millimeter", "mm", 1_600, 1_000_000, 6);

    /// <summary>One centimeter is 16,000 stored values; accepts up to seven fractional digits.</summary>
    public static LengthUnit Centimeter { get; } = new("Centimeter", "cm", 16_000, 10_000_000, 7);

    /// <summary>One meter is 1,600,000 stored values; accepts up to nine fractional digits.</summary>
    public static LengthUnit Meter { get; } = new("Meter", "m", 1_600_000, 1_000_000_000, 9);

    private LengthUnit(
        string name,
        string symbol,
        long internalUnitsPerUnit,
        long decimalScale,
        int precision)
        : base(name, symbol)
    {
        InternalUnitsPerUnit = internalUnitsPerUnit;
        DecimalScale = decimalScale;
        Precision = precision;
    }

    internal long InternalUnitsPerUnit { get; }

    internal long DecimalScale { get; }

    internal int Precision { get; }
}
