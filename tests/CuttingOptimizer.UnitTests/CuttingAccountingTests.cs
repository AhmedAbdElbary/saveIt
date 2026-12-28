using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using static CuttingOptimizer.UnitTests.SettingsTests;

namespace CuttingOptimizer.UnitTests;

public class CuttingAccountingTests
{
    [Theory]
    [InlineData(100, true, 0)]
    [InlineData(97, true, 3)]
    [InlineData(99, false, 0)]
    public void Actual_cut_full_kerf_observes_exact_and_near_fit_rules(
        long pieceLength, bool feasible, long expectedKerf)
    {
        var result = Fresh(Settings(blade: Units(3)), pieceLength);

        Assert.True(result.IsSuccess);
        Assert.Equal(feasible, result.Value!.IsFeasible);
        if (feasible)
        {
            Assert.Equal(expectedKerf, result.Value.AccountedKerf!.Value.InternalValue);
            Assert.Equal(0, result.Value.ResultingBar!.RemainingLength.InternalValue);
        }
        else
        {
            Assert.Null(result.Value.AccountedKerf);
            Assert.Equal(PlacementFailureReason.FullKerfDoesNotFit, result.Value.FailureReason);
        }
    }

    [Fact]
    public void Actual_cut_partial_kerf_charges_only_stock_material_and_keeps_configured_width()
    {
        var settings = Settings(
            blade: Units(3),
            policy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);
        var result = Fresh(settings, 99);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsFeasible);
        Assert.Equal(3, settings.BladeWidth.InternalValue);
        Assert.Equal(1, result.Value.AccountedKerf!.Value.InternalValue);
        Assert.Equal(0, result.Value.ResultingBar!.RemainingLength.InternalValue);
    }

    [Theory]
    [InlineData(ActualCutBoundaryPolicy.RequireFullKerf)]
    [InlineData(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd)]
    public void Actual_cut_exact_fit_never_charges_additional_kerf(ActualCutBoundaryPolicy policy)
    {
        var result = Fresh(Settings(blade: Units(3), policy: policy), 100);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsFeasible);
        Assert.Equal(0, result.Value.AccountedKerf!.Value.InternalValue);
        Assert.Equal(0, result.Value.ResultingBar!.RemainingLength.InternalValue);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    public void Conservative_accounting_requires_full_kerf_even_on_exact_fit(long pieceLength)
    {
        var result = Fresh(Settings(blade: Units(3), mode: KerfAccountingMode.ConservativePerPiece), pieceLength);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.IsFeasible);
        Assert.Equal(PlacementFailureReason.FullKerfDoesNotFit, result.Value.FailureReason);
    }

    [Fact]
    public void Conservative_accounting_accepts_piece_plus_full_kerf_at_capacity()
    {
        var result = Fresh(Settings(blade: Units(3), mode: KerfAccountingMode.ConservativePerPiece), 97);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsFeasible);
        Assert.Equal(3, result.Value.AccountedKerf!.Value.InternalValue);
        Assert.Equal(0, result.Value.ResultingBar!.RemainingLength.InternalValue);
    }

    [Fact]
    public void Conservative_accounting_rejects_partial_boundary_policy()
    {
        var result = CuttingBar.Create(Settings(
            blade: Units(3),
            mode: KerfAccountingMode.ConservativePerPiece,
            policy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Field == "settings.boundaryPolicy");
    }

    [Fact]
    public void Sequence_uses_exact_fit_exemption_and_balances_material()
    {
        var bar = CuttingBar.Create(Settings(blade: Units(3))).Value!;
        var first = bar.EvaluatePlacement(Units(48)).Value!;
        Assert.True(first.IsFeasible);
        Assert.Equal(3, first.AccountedKerf!.Value.InternalValue);

        var second = first.ResultingBar!.EvaluatePlacement(Units(49)).Value!;
        Assert.True(second.IsFeasible);
        var completed = second.ResultingBar!;

        Assert.Equal(97, completed.PiecesLength.InternalValue);
        Assert.Equal(3, completed.AccountedKerf.InternalValue);
        Assert.Equal(0, completed.RemainingLength.InternalValue);
        Assert.Equal(100, completed.AccountedMaterialLength.InternalValue);
        Assert.Equal(2, completed.PieceCount);
    }

    [Fact]
    public void Trims_are_deducted_once_and_material_balance_includes_both()
    {
        var settings = new CuttingSettings(
            LengthUnit.Millimeter,
            Units(120),
            Units(3),
            KerfAccountingMode.ActualCut,
            Units(0),
            Units(5),
            Units(5));
        var created = CuttingBar.Create(settings);
        Assert.True(created.IsSuccess);

        var first = created.Value!.EvaluatePlacement(Units(50)).Value!;
        Assert.True(first.IsFeasible);
        var second = first.ResultingBar!.EvaluatePlacement(Units(54)).Value!;
        Assert.True(second.IsFeasible);
        var completed = second.ResultingBar!;

        Assert.Equal(110, completed.UsableLength.InternalValue);
        Assert.Equal(104, completed.PiecesLength.InternalValue);
        Assert.Equal(6, completed.AccountedKerf.InternalValue);
        Assert.Equal(0, completed.RemainingLength.InternalValue);
        Assert.Equal(120, completed.AccountedMaterialLength.InternalValue);
        Assert.Equal(16, completed.DiscardedLength.InternalValue);
    }

    [Theory]
    [InlineData(96, 4, 0, 4, 0)]
    [InlineData(95, 5, 5, 0, 0)]
    [InlineData(94, 6, 6, 0, 0)]
    [InlineData(100, 0, 0, 0, 0)]
    public void Remainders_follow_positive_threshold_and_zero_rules(
        long pieceLength, long expectedRemainder, long expectedReusable, long expectedScrap, long expectedKerf)
    {
        var settings = Settings(blade: Units(0), minimum: Units(5));
        var result = Fresh(settings, pieceLength);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsFeasible);
        var bar = result.Value.ResultingBar!;
        Assert.Equal(expectedKerf, bar.AccountedKerf.InternalValue);
        Assert.Equal(expectedRemainder, bar.RemainingLength.InternalValue);
        Assert.Equal(expectedReusable, bar.ReusableRemnantLength.InternalValue);
        Assert.Equal(expectedScrap, bar.ScrapLength.InternalValue);
    }

    [Fact]
    public void Zero_threshold_classifies_every_positive_remainder_as_reusable()
    {
        var result = Fresh(Settings(blade: Units(0), minimum: Units(0)), 99);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsFeasible);
        Assert.Equal(1, result.Value.ResultingBar!.ReusableRemnantLength.InternalValue);
        Assert.Equal(0, result.Value.ResultingBar.ScrapLength.InternalValue);
    }

    [Fact]
    public void Fresh_bar_helper_matches_sequential_placement()
    {
        var settings = Settings(blade: Units(3));
        var fresh = CuttingBar.EvaluateFreshBar(settings, Units(97));
        var sequential = CuttingBar.Create(settings).Value!.EvaluatePlacement(Units(97));

        Assert.Equal(sequential.IsSuccess, fresh.IsSuccess);
        Assert.Equal(sequential.Value!.IsFeasible, fresh.Value!.IsFeasible);
        Assert.Equal(
            sequential.Value.ResultingBar!.AccountedKerf.InternalValue,
            fresh.Value.ResultingBar!.AccountedKerf.InternalValue);
    }

    [Fact]
    public void Zero_usable_length_cannot_accept_a_positive_piece()
    {
        var settings = Settings(start: Units(50), end: Units(50));
        var bar = CuttingBar.Create(settings).Value!;
        Assert.Equal(0, bar.UsableLength.InternalValue);

        var result = bar.EvaluatePlacement(Units(1));
        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.IsFeasible);
        Assert.Equal(PlacementFailureReason.PieceExceedsRemaining, result.Value.FailureReason);
    }

    [Fact]
    public void Invalid_settings_and_piece_lengths_are_reported()
    {
        Assert.False(CuttingBar.Create(Settings(start: Units(51), end: Units(50))).IsSuccess);
        Assert.False(CuttingBar.Create(null).IsSuccess);

        var bar = CuttingBar.Create(Settings()).Value!;
        Assert.False(bar.EvaluatePlacement(default).IsSuccess);
        Assert.False(CuttingBar.EvaluateFreshBar(Settings(), default).IsSuccess);
    }

    private static Domain.Validation.CreationResult<PlacementEvaluation> Fresh(
        CuttingSettings settings,
        long pieceLength)
    {
        return CuttingBar.EvaluateFreshBar(settings, Units(pieceLength));
    }
}
