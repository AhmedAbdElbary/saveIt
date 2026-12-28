using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using static CuttingOptimizer.UnitTests.SettingsTests;

namespace CuttingOptimizer.UnitTests;

public class CuttingProblemFactoryTests
{
    [Fact]
    public void Creation_normalizes_names_preserves_rows_and_snapshots_the_collection()
    {
        var row = new RequiredPiece("A", Units(1), 2);
        var rows = new List<RequiredPiece?> { row };
        var settings = Settings();
        var result = CuttingProblemFactory.Create("  Steel / (A)  ", " 角  A ", settings, rows);
        Assert.True(result.IsSuccess);
        var problem = result.Value!;
        rows.Clear();
        Assert.Equal("Steel / (A)", problem.Material);
        Assert.Equal("角  A", problem.Profile);
        Assert.Same(settings, problem.Settings);
        Assert.Same(row, Assert.Single(problem.Pieces));
        Assert.Equal("A", row.LineId);
        Assert.Equal(Units(1), row.Length);
        Assert.Equal(2, row.Quantity);
        Assert.Throws<NotSupportedException>(() => ((IList<RequiredPiece>)problem.Pieces).Clear());
        Assert.Empty(typeof(CuttingProblem).GetConstructors());
    }

    [Fact]
    public void Immutable_models_expose_no_public_setters()
    {
        foreach (var type in new[] { typeof(CuttingSettings), typeof(RequiredPiece), typeof(CuttingProblem) })
        {
            Assert.All(type.GetProperties(), property => Assert.False(property.SetMethod?.IsPublic ?? false));
        }
    }

    [Fact]
    public void Missing_and_blank_group_names_and_missing_demand_are_notifications()
    {
        var result = CuttingProblemFactory.Create(null, " ", null, null);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Equal(new[] { "material", "profile", "settings", "demand" }, result.Errors.Select(error => error.Field));
        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), []).IsSuccess);
        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), [null]).IsSuccess);
    }

    [Fact]
    public void Factory_uses_both_name_and_identifier_validators()
    {
        Assert.False(CuttingProblemFactory.Create(new string('m', 129), "p", Settings(), [new("a", Units(1), 1)]).IsSuccess);
        Assert.False(CuttingProblemFactory.Create("m", new string('p', 129), Settings(), [new("a", Units(1), 1)]).IsSuccess);
        foreach (var id in new[] { null, "", " ", " a", "a ", "a/b", new string('x', 65), "é", "\ud800" })
        {
            Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), [new(id, Units(1), 1)]).IsSuccess);
        }
    }

    [Theory]
    [InlineData("a", "a", false)]
    [InlineData("a", "A", true)]
    [InlineData("1", "._-", true)]
    public void Line_identity_is_unique_case_sensitive_and_ordinal(string first, string second, bool valid)
    {
        var result = CuttingProblemFactory.Create("m", "p", Settings(),
            [new(first, Units(1), 1), new(second, Units(1), 1)]);
        Assert.Equal(valid, result.IsSuccess);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    [InlineData(10_001)]
    [InlineData(long.MaxValue)]
    public void Invalid_or_excessive_quantities_are_rejected_without_expansion(long quantity)
    {
        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), [new("a", Units(1), quantity)]).IsSuccess);
    }

    [Theory]
    [InlineData(9_999, 1, true)]
    [InlineData(10_000, 1, false)]
    [InlineData(1, long.MaxValue, false)]
    [InlineData(long.MaxValue, long.MaxValue, false)]
    public void Expanded_count_cap_is_checked_across_rows(long first, long second, bool valid)
    {
        Assert.Equal(valid, CuttingProblemFactory.Create("m", "p", Settings(),
            [new("a", Units(1), first), new("b", Units(1), second)]).IsSuccess);
    }

    [Fact]
    public void Exact_expanded_limit_preserves_a_single_unexpanded_row()
    {
        var problem = CuttingProblemFactory.Create("m", "p", Settings(), [new("a", Units(1), 10_000)]).Value!;
        Assert.Equal(10_000, Assert.Single(problem.Pieces).Quantity);
    }

    [Theory]
    [InlineData(1_000, true)]
    [InlineData(1_001, false)]
    public void Demand_row_cap_is_inclusive(int count, bool valid)
    {
        var rows = Enumerable.Range(0, count).Select(i => new RequiredPiece(i.ToString(), Units(1), 1));
        Assert.Equal(valid, CuttingProblemFactory.Create("m", "p", Settings(), rows).IsSuccess);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Infinite_input_is_consumed_at_most_1001_times_and_disposed(bool invalidRows)
    {
        var consumed = 0;
        var disposed = false;
        IEnumerable<RequiredPiece?> Rows()
        {
            try
            {
                while (true)
                {
                    consumed++;
                    if (consumed > 1_001)
                    {
                        throw new InvalidOperationException("Enumeration was not bounded.");
                    }

                    yield return invalidRows ? null : new(consumed.ToString(), Units(1), 1);
                }
            }
            finally
            {
                disposed = true;
            }
        }

        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), Rows()).IsSuccess);
        Assert.Equal(1_001, consumed);
        Assert.True(disposed);
    }

    [Theory]
    [InlineData(99, KerfAccountingMode.ActualCut)]
    [InlineData(100, KerfAccountingMode.ConservativePerPiece)]
    [InlineData(101, KerfAccountingMode.ActualCut)]
    public void Structural_success_is_not_a_fresh_bar_feasibility_guarantee(long piece, KerfAccountingMode mode)
    {
        var settings = Settings(blade: Units(3), mode: mode);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(CuttingProblemFactory.Create("m", "p", settings, [new("a", Units(piece), 1)]).IsSuccess);
        }
    }

    [Theory]
    [InlineData(2, 3, 2, 3, true)]
    [InlineData(2, 3, 3, 3, false)]
    [InlineData(2, 3, 2, 4, false)]
    [InlineData(1_001, 10_001, 1_001, 10_001, true)]
    public void Configured_lower_and_higher_demand_caps_are_enforced(
        int rowCap, long pieceCap, int rows, long pieces, bool valid)
    {
        var demand = Enumerable.Range(0, rows)
            .Select(i => new RequiredPiece(i.ToString(), Units(1), i == 0 ? pieces - rows + 1 : 1));
        Assert.Equal(valid, CuttingProblemFactory.Create("m", "p", Settings(), demand,
            new DemandLimits(rowCap, pieceCap)).IsSuccess);
    }

    [Fact]
    public void Configured_long_maximum_sums_safely_and_int_maximum_rows_do_not_preallocate()
    {
        var limits = new DemandLimits(int.MaxValue, long.MaxValue);
        Assert.True(CuttingProblemFactory.Create("m", "p", Settings(),
            [new("a", Units(1), long.MaxValue - 1), new("b", Units(1), 1)], limits).IsSuccess);
        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(),
            [new("a", Units(1), long.MaxValue), new("b", Units(1), 1)], limits).IsSuccess);
    }

    [Fact]
    public void Custom_row_limit_bounds_enumeration_and_preserves_immutable_snapshot()
    {
        var consumed = 0;
        var disposed = false;
        IEnumerable<RequiredPiece> Rows()
        {
            try
            {
                while (true)
                {
                    consumed++;
                    if (consumed > 3) throw new InvalidOperationException("Unbounded enumeration.");
                    yield return new(consumed.ToString(), Units(1), 1);
                }
            }
            finally
            {
                disposed = true;
            }
        }

        var limits = new DemandLimits(2, 5);
        Assert.False(CuttingProblemFactory.Create("m", "p", Settings(), Rows(), limits).IsSuccess);
        Assert.Equal(3, consumed);
        Assert.True(disposed);
        var rows = new List<RequiredPiece?> { new("a", Units(1), 5) };
        var result = CuttingProblemFactory.Create("m", "p", Settings(), rows, limits);
        rows.Clear();
        Assert.Equal(5, Assert.Single(result.Value!.Pieces).Quantity);
        Assert.All(typeof(DemandLimits).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic ?? false));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(int.MinValue, 1)]
    [InlineData(1, 0)]
    [InlineData(1, -1)]
    [InlineData(1, long.MinValue)]
    public void Nonpositive_demand_configuration_is_rejected(int rows, long pieces)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DemandLimits(rows, pieces));
    }
}
