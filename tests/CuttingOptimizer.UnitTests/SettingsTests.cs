using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public class SettingsTests
{
    [Fact]
    public void Required_physical_inputs_cannot_be_omitted_while_only_approved_defaults_exist()
    {
        var parameters = Assert.Single(typeof(CuttingSettings).GetConstructors()).GetParameters();
        Assert.Equal(new[] { "unit", "stockLength", "bladeWidth", "kerfAccountingMode", "minimumReusableLength" },
            parameters.Where(parameter => !parameter.IsOptional).Select(parameter => parameter.Name));
        var settings = Settings();
        Assert.Equal(0, settings.StartTrim.InternalValue);
        Assert.Equal(0, settings.EndTrim.InternalValue);
        Assert.Equal(ActualCutBoundaryPolicy.RequireFullKerf, settings.BoundaryPolicy);
        Assert.Equal(OptimizationObjective.BarsThenWaste, settings.Objective);
        Assert.Equal(0, settings.BladeWidth.InternalValue);
        Assert.Equal(0, settings.MinimumReusableLength.InternalValue);
        Assert.True(Create(settings).IsSuccess);
    }

    [Fact]
    public void Missing_settings_and_unit_and_zero_positive_lengths_are_rejected()
    {
        Assert.Contains(Create(null).Errors, error => error.Field == "settings");
        Assert.Contains(Create(new(null, Units(100), default, KerfAccountingMode.ActualCut, default)).Errors,
            error => error.Field == "settings.unit");
        Assert.Contains(Create(new(LengthUnit.Millimeter, default, default, KerfAccountingMode.ActualCut, default)).Errors,
            error => error.Field == "settings.stockLength");
        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), [new("id", default, 1)]).IsSuccess);
    }

    [Fact]
    public void Every_length_field_checks_the_individual_range()
    {
        foreach (var invalid in new[] { -1L, LengthOperations.MaxInternalUnits + 1, long.MaxValue, long.MinValue })
        {
            var length = UncheckedLength(invalid);
            foreach (var settings in new[]
            {
                new CuttingSettings(LengthUnit.Millimeter, length, default, KerfAccountingMode.ActualCut, default),
                Settings(blade: length), Settings(minimum: length), Settings(start: length), Settings(end: length)
            })
            {
                Assert.False(Create(settings).IsSuccess);
            }

            Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), [new("id", length, 1)]).IsSuccess);
        }
    }

    [Fact]
    public void Individual_maximums_and_smallest_positive_values_are_valid()
    {
        var maximum = Units(LengthOperations.MaxInternalUnits);
        var settings = new CuttingSettings(LengthUnit.Meter, maximum, maximum,
            KerfAccountingMode.ActualCut, maximum, maximum, default);
        Assert.True(Create(settings).IsSuccess);
        Assert.True(CuttingProblemFactory.Create("m", "p", Settings(), [new("id", maximum, 1)]).IsSuccess);
        Assert.True(Create(new(LengthUnit.Millimeter, Units(1), default, KerfAccountingMode.ActualCut, default)).IsSuccess);
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(40, 60, true)]
    [InlineData(100, 0, true)]
    [InlineData(0, 100, true)]
    [InlineData(40, 61, false)]
    [InlineData(101, 0, false)]
    public void Combined_trim_boundary_is_checked_using_internal_values(long start, long end, bool valid)
    {
        Assert.Equal(valid, Create(Settings(start: Units(start), end: Units(end))).IsSuccess);
    }

    [Fact]
    public void Combined_maximum_trims_are_rejected_without_overflow()
    {
        var maximum = Units(LengthOperations.MaxInternalUnits);
        Assert.False(Create(new(LengthUnit.Millimeter, maximum, default,
            KerfAccountingMode.ActualCut, default, maximum, maximum)).IsSuccess);
    }

    [Theory]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.RequireFullKerf, true)]
    [InlineData(KerfAccountingMode.ActualCut, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, true)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.RequireFullKerf, true)]
    [InlineData(KerfAccountingMode.ConservativePerPiece, ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, false)]
    public void Policy_combinations_are_explicit(KerfAccountingMode mode, ActualCutBoundaryPolicy policy, bool valid)
    {
        Assert.Equal(valid, Create(Settings(mode: mode, policy: policy)).IsSuccess);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void Unknown_enum_values_are_rejected(int value)
    {
        Assert.False(Create(Settings(mode: (KerfAccountingMode)value)).IsSuccess);
        Assert.False(Create(Settings(policy: (ActualCutBoundaryPolicy)value)).IsSuccess);
        Assert.False(Create(Settings(objective: (OptimizationObjective)value)).IsSuccess);
    }

    [Theory]
    [InlineData(OptimizationObjective.BarsThenWaste)]
    [InlineData(OptimizationObjective.WasteThenBars)]
    public void Approved_objectives_are_preserved(OptimizationObjective objective)
    {
        Assert.Equal(objective, Create(Settings(objective: objective)).Value!.Settings.Objective);
    }

    [Fact]
    public void Display_units_cannot_change_physical_trim_constraints()
    {
        foreach (var unit in new[] { LengthUnit.Millimeter, LengthUnit.Centimeter, LengthUnit.Meter })
        {
            var stock = LengthOperations.WithDisplayUnit(Units(100), unit);
            var start = LengthOperations.WithDisplayUnit(Units(40), LengthUnit.Meter);
            var end = LengthOperations.WithDisplayUnit(Units(60), LengthUnit.Centimeter);
            Assert.True(Create(new(unit, stock, default, KerfAccountingMode.ActualCut, default, start, end)).IsSuccess);
            Assert.False(Create(new(unit, stock, default, KerfAccountingMode.ActualCut, default, start, Units(61))).IsSuccess);
        }
    }

    internal static Length Units(long value)
    {
        return LengthOperations.FromInternalUnits(value, LengthUnit.Millimeter, allowZero: true);
    }

    internal static CuttingSettings Settings(
        Length blade = default, Length minimum = default, Length start = default, Length end = default,
        KerfAccountingMode mode = KerfAccountingMode.ActualCut,
        ActualCutBoundaryPolicy policy = ActualCutBoundaryPolicy.RequireFullKerf,
        OptimizationObjective objective = OptimizationObjective.BarsThenWaste)
    {
        return new(LengthUnit.Millimeter, Units(100), blade, mode, minimum, start, end, policy, objective);
    }

    private static Domain.Validation.CreationResult<CuttingProblem> Create(CuttingSettings? settings)
    {
        return CuttingProblemFactory.Create("material", "profile", settings, [new("id", Units(1), 1)]);
    }

    private static Length UncheckedLength(long value)
    {
        object length = default(Length);
        typeof(Length).GetProperty(nameof(Length.InternalValue))!.SetValue(length, value);
        return (Length)length;
    }
}
