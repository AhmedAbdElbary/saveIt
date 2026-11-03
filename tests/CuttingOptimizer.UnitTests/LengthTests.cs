using System.Globalization;
using CuttingOptimizer.Domain;

namespace CuttingOptimizer.UnitTests;

public class LengthTests
{
    [Theory]
    [InlineData(LengthUnit.Millimeter, "1", 100L)]
    [InlineData(LengthUnit.Centimeter, "1", 1_000L)]
    [InlineData(LengthUnit.Meter, "1", 100_000L)]
    [InlineData(LengthUnit.Millimeter, "0.01", 1L)]
    [InlineData(LengthUnit.Centimeter, "0.001", 1L)]
    [InlineData(LengthUnit.Meter, "0.00001", 1L)]
    [InlineData(LengthUnit.Millimeter, "1000000.00", 100_000_000L)]
    [InlineData(LengthUnit.Centimeter, "100000.000", 100_000_000L)]
    [InlineData(LengthUnit.Meter, "1000.00000", 100_000_000L)]
    [InlineData(LengthUnit.Millimeter, "999999.99", 99_999_999L)]
    [InlineData(LengthUnit.Centimeter, "99999.999", 99_999_999L)]
    [InlineData(LengthUnit.Meter, "999.99999", 99_999_999L)]
    [InlineData(LengthUnit.Millimeter, "000012.30", 1_230L)]
    public void Parse_preserves_exact_internal_units(LengthUnit unit, string text, long expected)
    {
        Assert.Equal(expected, Length.Parse(text, unit, allowZero: false).InternalUnits);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("1\n")]
    [InlineData("1\t")]
    [InlineData("1\0")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("+0")]
    [InlineData("-0")]
    [InlineData(".1")]
    [InlineData("1.")]
    [InlineData("1..0")]
    [InlineData("1.0.0")]
    [InlineData("1,000")]
    [InlineData("1,2")]
    [InlineData("1_000")]
    [InlineData("1e2")]
    [InlineData("1E+2")]
    [InlineData("0x10")]
    [InlineData("1 mm")]
    [InlineData("1mm")]
    [InlineData("1in")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("١")]
    [InlineData("１")]
    [InlineData("1．2")]
    public void Parse_rejects_invalid_syntax_in_every_unit(string text)
    {
        foreach (var unit in Enum.GetValues<LengthUnit>())
        {
            Assert.Throws<FormatException>(() => Length.Parse(text, unit, allowZero: true));
        }
    }

    [Theory]
    [InlineData(LengthUnit.Millimeter, "0.001")]
    [InlineData(LengthUnit.Millimeter, "1.000")]
    [InlineData(LengthUnit.Centimeter, "0.0001")]
    [InlineData(LengthUnit.Centimeter, "1.0000")]
    [InlineData(LengthUnit.Meter, "0.000001")]
    [InlineData(LengthUnit.Meter, "1.000000")]
    public void Parse_rejects_excess_fractional_digits_even_when_zero(LengthUnit unit, string text)
    {
        Assert.Throws<FormatException>(() => Length.Parse(text, unit, allowZero: true));
    }

    [Fact]
    public void Very_long_decimal_tails_cannot_round_to_a_valid_value()
    {
        foreach (var unit in Enum.GetValues<LengthUnit>())
        {
            Assert.Throws<FormatException>(() =>
                Length.Parse("1." + new string('0', 10_000) + "1", unit, allowZero: false));
            Assert.Throws<FormatException>(() =>
                Length.Parse("0." + new string('9', 10_000), unit, allowZero: true));
        }
    }

    [Theory]
    [InlineData(LengthUnit.Millimeter)]
    [InlineData(LengthUnit.Centimeter)]
    [InlineData(LengthUnit.Meter)]
    public void Whole_number_and_scaling_overflow_fail_explicitly(LengthUnit unit)
    {
        Assert.Throws<OverflowException>(() =>
            Length.Parse("9223372036854775808", unit, allowZero: false));
        Assert.Throws<OverflowException>(() =>
            Length.Parse("9223372036854775807", unit, allowZero: false));
        Assert.Throws<OverflowException>(() =>
            Length.Parse(new string('9', 10_000), unit, allowZero: false));
    }

    [Fact]
    public void Addition_to_scaled_whole_is_checked()
    {
        Assert.Throws<OverflowException>(() =>
            Length.Parse("92233720368547758.08", LengthUnit.Millimeter, allowZero: false));
        Assert.Throws<OverflowException>(() =>
            Length.Parse("9223372036854775.808", LengthUnit.Centimeter, allowZero: false));
        Assert.Throws<OverflowException>(() =>
            Length.Parse("92233720368547.75808", LengthUnit.Meter, allowZero: false));
    }

    [Theory]
    [InlineData(LengthUnit.Millimeter, "1000000.01")]
    [InlineData(LengthUnit.Centimeter, "100000.001")]
    [InlineData(LengthUnit.Meter, "1000.00001")]
    public void Parse_rejects_values_above_the_individual_limit(LengthUnit unit, string text)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Length.Parse(text, unit, allowZero: false));
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(100_000_001L)]
    [InlineData(long.MaxValue)]
    public void Canonical_factory_enforces_the_individual_range(long internalUnits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Length.FromInternalUnits(internalUnits, allowZero: true));
    }

    [Fact]
    public void Canonical_factory_preserves_boundary_values()
    {
        Assert.Equal(1, Length.FromInternalUnits(1, allowZero: false).InternalUnits);
        Assert.Equal(100_000_000, Length.FromInternalUnits(100_000_000, allowZero: false).InternalUnits);
    }

    [Theory]
    [InlineData(LengthUnit.Millimeter, "0.00")]
    [InlineData(LengthUnit.Centimeter, "00.000")]
    [InlineData(LengthUnit.Meter, "000.00000")]
    public void Caller_must_explicitly_allow_zero(LengthUnit unit, string text)
    {
        Assert.Equal(default, Length.Parse(text, unit, allowZero: true));
        Assert.Equal("0", Length.Parse(text, unit, allowZero: true).Format(unit));
        Assert.Throws<ArgumentOutOfRangeException>(() => Length.Parse(text, unit, allowZero: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => Length.FromInternalUnits(0, allowZero: false));
        Assert.Equal(default, Length.FromInternalUnits(0, allowZero: true));
    }

    [Fact]
    public void Null_text_and_unknown_units_fail_explicitly()
    {
        Assert.Throws<ArgumentNullException>(() =>
            Length.Parse(null!, LengthUnit.Millimeter, allowZero: true));
        foreach (var unit in new[] { (LengthUnit)(-1), (LengthUnit)3, (LengthUnit)int.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Length.Parse("1", unit, allowZero: true));
            Assert.Throws<ArgumentOutOfRangeException>(() => default(Length).Format(unit));
        }
    }

    [Theory]
    [InlineData(1L, "0.01", "0.001", "0.00001")]
    [InlineData(10L, "0.1", "0.01", "0.0001")]
    [InlineData(100L, "1", "0.1", "0.001")]
    [InlineData(1_000L, "10", "1", "0.01")]
    [InlineData(100_000L, "1000", "100", "1")]
    [InlineData(1_230L, "12.3", "1.23", "0.0123")]
    [InlineData(12_345_678L, "123456.78", "12345.678", "123.45678")]
    [InlineData(99_999_999L, "999999.99", "99999.999", "999.99999")]
    [InlineData(100_000_000L, "1000000", "100000", "1000")]
    public void Format_is_exact_minimal_and_unit_conversion_preserves_equality(
        long internalUnits, string millimeters, string centimeters, string meters)
    {
        var length = Length.FromInternalUnits(internalUnits, allowZero: false);
        var examples = new[]
        {
            (LengthUnit.Millimeter, millimeters),
            (LengthUnit.Centimeter, centimeters),
            (LengthUnit.Meter, meters)
        };
        foreach (var (unit, text) in examples)
        {
            Assert.Equal(text, length.Format(unit));
            var parsed = Length.Parse(text, unit, allowZero: false);
            Assert.Equal(length, parsed);
            Assert.Equal(length.GetHashCode(), parsed.GetHashCode());
        }
    }

    [Fact]
    public void Parsing_leading_zeros_does_not_change_physical_length()
    {
        var parsed = Length.Parse(new string('0', 10_000) + "12.30",
            LengthUnit.Millimeter, allowZero: false);
        Assert.Equal("12.3", parsed.Format(LengthUnit.Millimeter));
        Assert.Equal(1_230, parsed.InternalUnits);
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("ar-EG")]
    [InlineData("en-US")]
    public void Parsing_and_formatting_are_culture_independent(string cultureName)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var length = Length.Parse("00012.30", LengthUnit.Millimeter, allowZero: false);
            Assert.Equal("12.3", length.Format(LengthUnit.Millimeter));
            Assert.Equal("1.23", length.Format(LengthUnit.Centimeter));
            Assert.Equal("0.0123", length.Format(LengthUnit.Meter));
            Assert.Throws<FormatException>(() =>
                Length.Parse("12,30", LengthUnit.Millimeter, allowZero: false));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void Deterministic_grid_samples_round_trip_in_all_units()
    {
        foreach (var unit in Enum.GetValues<LengthUnit>())
        {
            for (long internalUnits = 0; internalUnits <= Length.MaxInternalUnits; internalUnits += 4_999)
            {
                var original = Length.FromInternalUnits(internalUnits, allowZero: true);
                var text = original.Format(unit);
                Assert.Equal(original, Length.Parse(text, unit, allowZero: true));
            }
        }
    }
}
