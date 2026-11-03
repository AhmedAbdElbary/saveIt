using System.Globalization;
using CuttingOptimizer.Domain;

namespace CuttingOptimizer.UnitTests;

public class LengthTests
{
    [Theory]
    [MemberData(nameof(MetricLengthExamples))]
    public void Parse_preserves_exact_internal_units(LengthUnit unit, string text, long expected)
    {
        var length = LengthOperations.Parse(text, unit, allowZero: false);
        Assert.Equal(expected, length.InternalValue);
        Assert.Equal(unit, length.DisplayUnit);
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
    [InlineData("1/64")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("١")]
    [InlineData("１")]
    [InlineData("1．2")]
    public void Parse_rejects_invalid_syntax_in_every_unit(string text)
    {
        foreach (var unit in SupportedUnits)
        {
            Assert.Throws<FormatException>(() => LengthOperations.Parse(text, unit, allowZero: true));
        }
    }

    [Theory]
    [MemberData(nameof(ExcessPrecisionExamples))]
    public void Parse_rejects_excess_fractional_digits_even_when_zero(LengthUnit unit, string text)
    {
        Assert.Throws<FormatException>(() => LengthOperations.Parse(text, unit, allowZero: true));
    }

    [Theory]
    [MemberData(nameof(OffGridExamples))]
    public void Parse_rejects_values_that_do_not_land_on_the_internal_grid(LengthUnit unit, string text)
    {
        Assert.Throws<FormatException>(() => LengthOperations.Parse(text, unit, allowZero: true));
    }

    [Fact]
    public void Very_long_decimal_tails_cannot_round_to_a_valid_value()
    {
        foreach (var unit in SupportedUnits)
        {
            Assert.Throws<FormatException>(() =>
                LengthOperations.Parse("1." + new string('0', 10_000) + "1", unit, allowZero: false));
            Assert.Throws<FormatException>(() =>
                LengthOperations.Parse("0." + new string('9', 10_000), unit, allowZero: true));
        }
    }

    [Theory]
    [MemberData(nameof(SupportedLengthUnits))]
    public void Whole_number_and_scaling_overflow_fail_explicitly(LengthUnit unit)
    {
        Assert.Throws<OverflowException>(() =>
            LengthOperations.Parse("9223372036854775808", unit, allowZero: false));
        Assert.Throws<OverflowException>(() =>
            LengthOperations.Parse("9223372036854775807", unit, allowZero: false));
        Assert.Throws<OverflowException>(() =>
            LengthOperations.Parse(new string('9', 10_000), unit, allowZero: false));
    }

    [Fact]
    public void Adding_exact_fractional_units_to_a_large_whole_value_is_checked()
    {
        Assert.Throws<OverflowException>(() =>
            LengthOperations.Parse("5764607523034234.999375", LengthUnit.Millimeter, allowZero: false));
    }

    [Theory]
    [MemberData(nameof(AboveMaximumExamples))]
    public void Parse_rejects_values_above_the_individual_limit(LengthUnit unit, string text)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LengthOperations.Parse(text, unit, allowZero: false));
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(16_000_000_001L)]
    [InlineData(long.MaxValue)]
    public void Internal_value_factory_enforces_the_individual_range(long internalUnits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LengthOperations.FromInternalUnits(
                internalUnits, LengthUnit.Millimeter, allowZero: true));
    }

    [Fact]
    public void Internal_value_factory_preserves_boundary_values()
    {
        Assert.Equal(1, LengthOperations.FromInternalUnits(
            1, LengthUnit.Millimeter, allowZero: false).InternalValue);
        Assert.Equal(16_000_000_000, LengthOperations.FromInternalUnits(
            16_000_000_000, LengthUnit.Millimeter, allowZero: false).InternalValue);
    }

    [Theory]
    [MemberData(nameof(ZeroExamples))]
    public void Caller_must_explicitly_allow_zero(LengthUnit unit, string text)
    {
        var parsedZero = LengthOperations.Parse(text, unit, allowZero: true);
        Assert.Equal(default, parsedZero);
        Assert.Equal(unit, parsedZero.DisplayUnit);
        Assert.Equal("0", LengthOperations.Format(
            LengthOperations.WithDisplayUnit(default, unit)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LengthOperations.Parse(text, unit, allowZero: false));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LengthOperations.FromInternalUnits(0, unit, allowZero: false));
        var factoryZero = LengthOperations.FromInternalUnits(0, unit, allowZero: true);
        Assert.Equal(default, factoryZero);
        Assert.Equal(unit, factoryZero.DisplayUnit);
    }

    [Fact]
    public void Null_text_and_unknown_units_fail_explicitly()
    {
        Assert.Throws<ArgumentNullException>(() =>
            LengthOperations.Parse(null!, LengthUnit.Millimeter, allowZero: true));
        Assert.Throws<ArgumentNullException>(() =>
            LengthOperations.Parse("1", null!, allowZero: true));
        Assert.Throws<ArgumentNullException>(() =>
            LengthOperations.FromInternalUnits(1, null!, allowZero: true));
        Assert.Throws<ArgumentNullException>(() =>
            LengthOperations.WithDisplayUnit(default, null!));
    }

    [Theory]
    [InlineData(1L, "0.000625", "0.0000625", "0.000000625")]
    [InlineData(16L, "0.01", "0.001", "0.00001")]
    [InlineData(1_600L, "1", "0.1", "0.001")]
    [InlineData(16_000L, "10", "1", "0.01")]
    [InlineData(1_600_000L, "1000", "100", "1")]
    [InlineData(19_680L, "12.3", "1.23", "0.0123")]
    [InlineData(635L, "0.396875", "0.0396875", "0.000396875")]
    [InlineData(15_999_999_999L, "9999999.999375", "999999.9999375", "9999.999999375")]
    [InlineData(16_000_000_000L, "10000000", "1000000", "10000")]
    public void Format_is_exact_minimal_and_unit_conversion_preserves_equality(
        long internalUnits, string millimeters, string centimeters, string meters)
    {
        var length = LengthOperations.FromInternalUnits(
            internalUnits, LengthUnit.Millimeter, allowZero: false);
        var examples = new[]
        {
            (LengthUnit.Millimeter, millimeters),
            (LengthUnit.Centimeter, centimeters),
            (LengthUnit.Meter, meters)
        };
        foreach (var (unit, text) in examples)
        {
            var displayedLength = LengthOperations.WithDisplayUnit(length, unit);
            Assert.Equal(text, LengthOperations.Format(displayedLength));
            var parsed = LengthOperations.Parse(text, unit, allowZero: false);
            Assert.Equal(length, parsed);
            Assert.Equal(length.GetHashCode(), parsed.GetHashCode());
        }
    }

    [Fact]
    public void Parsing_leading_zeros_does_not_change_physical_length()
    {
        var parsed = LengthOperations.Parse(new string('0', 10_000) + "12.30",
            LengthUnit.Millimeter, allowZero: false);
        Assert.Equal("12.3", LengthOperations.Format(parsed));
        Assert.Equal(19_680, parsed.InternalValue);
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
            var length = LengthOperations.Parse("00012.300000", LengthUnit.Millimeter, allowZero: false);
            Assert.Equal("12.3", LengthOperations.Format(length));
            Assert.Equal("1.23", LengthOperations.Format(
                LengthOperations.WithDisplayUnit(length, LengthUnit.Centimeter)));
            Assert.Equal("0.0123", LengthOperations.Format(
                LengthOperations.WithDisplayUnit(length, LengthUnit.Meter)));
            Assert.Throws<FormatException>(() =>
                LengthOperations.Parse("12,30", LengthUnit.Millimeter, allowZero: false));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void Deterministic_grid_samples_round_trip_in_all_units()
    {
        foreach (var unit in SupportedUnits)
        {
            for (long internalUnits = 0; internalUnits <= LengthOperations.MaxInternalUnits; internalUnits += 499_999)
            {
                var original = LengthOperations.FromInternalUnits(
                    internalUnits, unit, allowZero: true);
                var text = LengthOperations.Format(original);
                Assert.Equal(original, LengthOperations.Parse(text, unit, allowZero: true));
            }
        }
    }

    [Fact]
    public void Length_exposes_no_public_mutator_or_constructor()
    {
        var internalValue = typeof(Length).GetProperty(nameof(Length.InternalValue))!;
        var displayUnit = typeof(Length).GetProperty(nameof(Length.DisplayUnit))!;
        Assert.Null(internalValue.GetSetMethod());
        Assert.Null(displayUnit.GetSetMethod());
        Assert.Empty(typeof(Length).GetConstructors());
        Assert.Empty(typeof(LengthUnit).GetConstructors());
    }

    [Fact]
    public void Equality_tracks_physical_length_but_not_display_unit()
    {
        var meters = LengthOperations.Parse("1", LengthUnit.Meter, allowZero: false);
        var centimeters = LengthOperations.Parse("100", LengthUnit.Centimeter, allowZero: false);

        Assert.Equal(meters, centimeters);
        Assert.Equal(meters.GetHashCode(), centimeters.GetHashCode());
        Assert.Equal(LengthUnit.Meter, meters.DisplayUnit);
        Assert.Equal(LengthUnit.Centimeter, centimeters.DisplayUnit);
    }

    [Fact]
    public void Length_unit_provides_shared_measurement_metadata()
    {
        Assert.IsAssignableFrom<MeasurementUnit>(LengthUnit.Millimeter);
        Assert.Equal("Millimeter", LengthUnit.Millimeter.Name);
        Assert.Equal("mm", LengthUnit.Millimeter.Symbol);
        Assert.Equal("Centimeter", LengthUnit.Centimeter.Name);
        Assert.Equal("cm", LengthUnit.Centimeter.Symbol);
        Assert.Equal("Meter", LengthUnit.Meter.Name);
        Assert.Equal("m", LengthUnit.Meter.Symbol);
    }

    [Fact]
    public void Formatting_default_zero_returns_zero_without_a_display_unit()
    {
        Assert.Equal("0", LengthOperations.Format(default));
    }

    public static TheoryData<LengthUnit, string, long> MetricLengthExamples => new()
    {
        { LengthUnit.Millimeter, "1", 1_600L },
        { LengthUnit.Centimeter, "1", 16_000L },
        { LengthUnit.Meter, "1", 1_600_000L },
        { LengthUnit.Millimeter, "0.01", 16L },
        { LengthUnit.Centimeter, "0.001", 16L },
        { LengthUnit.Meter, "0.00001", 16L },
        { LengthUnit.Millimeter, "10000000.000000", 16_000_000_000L },
        { LengthUnit.Centimeter, "1000000.0000000", 16_000_000_000L },
        { LengthUnit.Meter, "10000.000000000", 16_000_000_000L },
        { LengthUnit.Millimeter, "9999999.999375", 15_999_999_999L },
        { LengthUnit.Centimeter, "999999.9999375", 15_999_999_999L },
        { LengthUnit.Meter, "9999.999999375", 15_999_999_999L },
        { LengthUnit.Millimeter, "000012.30", 19_680L },
        { LengthUnit.Millimeter, "0.396875", 635L }
    };

    public static TheoryData<LengthUnit> SupportedLengthUnits => new()
    {
        { LengthUnit.Millimeter },
        { LengthUnit.Centimeter },
        { LengthUnit.Meter }
    };

    public static TheoryData<LengthUnit, string> ExcessPrecisionExamples => new()
    {
        { LengthUnit.Millimeter, "0.0000001" },
        { LengthUnit.Millimeter, "1.0000000" },
        { LengthUnit.Centimeter, "0.00000001" },
        { LengthUnit.Centimeter, "1.00000000" },
        { LengthUnit.Meter, "0.0000000001" },
        { LengthUnit.Meter, "1.0000000000" }
    };

    public static TheoryData<LengthUnit, string> OffGridExamples => new()
    {
        { LengthUnit.Millimeter, "0.000001" },
        { LengthUnit.Centimeter, "0.0000010" },
        { LengthUnit.Meter, "0.000001000" }
    };

    public static TheoryData<LengthUnit, string> AboveMaximumExamples => new()
    {
        { LengthUnit.Millimeter, "10000000.000625" },
        { LengthUnit.Centimeter, "1000000.0000625" },
        { LengthUnit.Meter, "10000.000000625" }
    };

    public static TheoryData<LengthUnit, string> ZeroExamples => new()
    {
        { LengthUnit.Millimeter, "0.000000" },
        { LengthUnit.Centimeter, "00.0000000" },
        { LengthUnit.Meter, "000.000000000" }
    };

    private static readonly LengthUnit[] SupportedUnits =
    [
        LengthUnit.Millimeter,
        LengthUnit.Centimeter,
        LengthUnit.Meter
    ];

}
