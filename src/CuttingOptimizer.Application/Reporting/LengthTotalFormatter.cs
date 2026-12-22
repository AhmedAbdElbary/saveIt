using System.Globalization;
using CuttingOptimizer.Domain;

namespace CuttingOptimizer.Application.Reporting;

/// <summary>
/// Formats aggregate internal-unit totals (1,600 per mm) without rounding or enforcing the single-length 10 km limit.
/// </summary>
public static class LengthTotalFormatter
{
    /// <summary>
    /// Formats a non-negative aggregate internal-unit total as invariant decimal text matching
    /// <see cref="LengthOperations.Format(Length)"/> rules, without a unit suffix.
    /// </summary>
    public static string FormatInternalUnits(long internalUnits, LengthUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (internalUnits < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(internalUnits),
                "Aggregate length total must not be negative.");
        }

        if (internalUnits == 0)
        {
            return "0";
        }

        var (unitScale, decimalScale, precision) = GetUnitScale(unit);

        var whole = (internalUnits / unitScale).ToString(CultureInfo.InvariantCulture);
        var remainder = internalUnits % unitScale;
        if (remainder == 0)
        {
            return whole;
        }

        var fraction = checked(remainder * (decimalScale / unitScale));
        var formattedFraction = fraction
            .ToString($"D{precision}", CultureInfo.InvariantCulture)
            .TrimEnd('0');
        return $"{whole}.{formattedFraction}";
    }

    private static (long UnitScale, long DecimalScale, int Precision) GetUnitScale(LengthUnit unit)
    {
        if (ReferenceEquals(unit, LengthUnit.Millimeter))
        {
            return (1_600L, 1_000_000L, 6);
        }

        if (ReferenceEquals(unit, LengthUnit.Centimeter))
        {
            return (16_000L, 10_000_000L, 7);
        }

        if (ReferenceEquals(unit, LengthUnit.Meter))
        {
            return (1_600_000L, 1_000_000_000L, 9);
        }

        throw new ArgumentOutOfRangeException(
            nameof(unit),
            $"Unsupported length unit '{unit.Name}' ({unit.Symbol}).");
    }
}
