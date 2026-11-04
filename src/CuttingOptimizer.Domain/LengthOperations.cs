using System.Globalization;

namespace CuttingOptimizer.Domain;

public readonly partial record struct Length
{
    public bool Equals(Length other) => InternalValue == other.InternalValue;

    public override int GetHashCode() => InternalValue.GetHashCode();
}

/// <summary>Creates, parses, and formats exact stored length values without rounding.</summary>
public static class LengthOperations
{
    /// <summary>The inclusive maximum for an individual length, equivalent to 10 km.</summary>
    public const long MaxInternalUnits = 16_000_000_000;

    /// <summary>Creates a length from its stored value and explicit display unit.</summary>
    public static Length FromInternalUnits(long internalUnits, LengthUnit displayUnit, bool allowZero)
    {
        GetUnitScale(displayUnit);
        if (internalUnits < 0 || internalUnits > MaxInternalUnits
            || (!allowZero && internalUnits == 0))
        {
            throw new ArgumentOutOfRangeException(nameof(internalUnits),
                "Length must be within the individual length limit and satisfy the caller's zero policy.");
        }

        return new Length { InternalValue = internalUnits, DisplayUnit = displayUnit };
    }

    /// <summary>Parses an exact decimal length in the supplied unit and zero policy.</summary>
    public static Length Parse(string text, LengthUnit unit, bool allowZero)
    {
        ArgumentNullException.ThrowIfNull(text);
        var (unitScale, decimalScale, precision) = GetUnitScale(unit);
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

        var fractionalUnitNumerator = checked(fraction * unitScale);
        if (fractionalUnitNumerator % decimalScale != 0)
        {
            throw new FormatException("Length cannot be represented on the supported internal unit grid.");
        }

        var internalUnits = checked(whole * unitScale + fractionalUnitNumerator / decimalScale);
        return FromInternalUnits(internalUnits, unit, allowZero);
    }

    /// <summary>Changes the display unit without changing the physical length.</summary>
    public static Length WithDisplayUnit(Length length, LengthUnit displayUnit)
    {
        GetUnitScale(displayUnit);
        return length with { DisplayUnit = displayUnit };
    }

    /// <summary>Formats the length using its display unit; zero formats as <c>0</c>.</summary>
    public static string Format(Length length)
    {
        if (length.InternalValue == 0)
        {
            return "0";
        }

        var unit = length.DisplayUnit
            ?? throw new InvalidOperationException("A display unit is required to format a non-zero length.");
        var (unitScale, decimalScale, precision) = GetUnitScale(unit);
        var whole = (length.InternalValue / unitScale).ToString(CultureInfo.InvariantCulture);
        var remainder = length.InternalValue % unitScale;
        if (remainder == 0)
        {
            return whole;
        }

        var fraction = checked(remainder * (decimalScale / unitScale));
        var formattedFraction = fraction.ToString($"D{precision}", CultureInfo.InvariantCulture).TrimEnd('0');
        return $"{whole}.{formattedFraction}";
    }

    // Each unit uses a power-of-ten decimal scale and an exact integer conversion factor.
    private static (long UnitScale, long DecimalScale, int Precision) GetUnitScale(LengthUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return (unit.InternalUnitsPerUnit, unit.DecimalScale, unit.Precision);
    }
}
