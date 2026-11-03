using System.Globalization;

namespace CuttingOptimizer.Domain;

public readonly record struct Length
{
    public const long MaxInternalUnits = 100_000_000;

    public long InternalUnits { get; }

    private Length(long internalUnits)
    {
        InternalUnits = internalUnits;
    }

    public static Length FromInternalUnits(long internalUnits, bool allowZero)
    {
        if (internalUnits < 0 || internalUnits > MaxInternalUnits
            || (!allowZero && internalUnits == 0))
        {
            throw new ArgumentOutOfRangeException(nameof(internalUnits),
                "Length must be within the individual length limit and satisfy the caller's zero policy.");
        }

        return new Length(internalUnits);
    }

    public static Length Parse(string text, LengthUnit unit, bool allowZero)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (scale, precision) = GetUnitScale(unit);
        if (text.Length == 0 || text[0] is < '0' or > '9')
        {
            throw new FormatException("Length must start with an ASCII digit.");
        }

        long whole = 0;
        long fraction = 0;
        var fractionalDigits = 0;
        var hasDecimalPoint = false;

        foreach (var character in text)
        {
            if (character == '.' && !hasDecimalPoint)
            {
                hasDecimalPoint = true;
                continue;
            }

            if (character is < '0' or > '9')
            {
                throw new FormatException("Length accepts only ASCII digits and a single decimal point.");
            }

            var digit = character - '0';
            if (hasDecimalPoint)
            {
                if (++fractionalDigits > precision)
                {
                    throw new FormatException("Length exceeds the selected unit's fractional digit limit.");
                }

                fraction = checked(fraction * 10 + digit);
            }
            else
            {
                whole = checked(whole * 10 + digit);
            }
        }

        if (hasDecimalPoint && fractionalDigits == 0)
        {
            throw new FormatException("A decimal point must be followed by digits.");
        }

        for (var index = fractionalDigits; index < precision; index++)
        {
            fraction = checked(fraction * 10);
        }

        return FromInternalUnits(checked(whole * scale + fraction), allowZero);
    }

    public string Format(LengthUnit unit)
    {
        var (scale, precision) = GetUnitScale(unit);
        var whole = (InternalUnits / scale).ToString(CultureInfo.InvariantCulture);
        var remainder = InternalUnits % scale;
        if (remainder == 0)
        {
            return whole;
        }

        var fraction = remainder.ToString($"D{precision}", CultureInfo.InvariantCulture).TrimEnd('0');
        return $"{whole}.{fraction}";
    }

    private static (long Scale, int Precision) GetUnitScale(LengthUnit unit) => unit switch
    {
        LengthUnit.Millimeter => (100, 2),
        LengthUnit.Centimeter => (1_000, 3),
        LengthUnit.Meter => (100_000, 5),
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unsupported length unit.")
    };
}
