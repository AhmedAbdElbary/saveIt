using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Settings;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public sealed class SettingsFileDraftIntegrationTests
{
    [Theory]
    [InlineData("mm", "6000", "0.000625", "5", "7.5", "150")]
    [InlineData("cm", "600", "0.0000625", "0.5", "0.75", "15")]
    [InlineData("m", "6", "0.000000625", "0.005", "0.0075", "0.15")]
    public void ApplyValidated_preserves_exact_grid_values_across_supported_units(
        string unitSymbol,
        string stockText,
        string bladeText,
        string startTrimText,
        string endTrimText,
        string remnantText)
    {
        var unit = ResolveUnit(unitSymbol);
        var settings = new CuttingSettings(
            unit,
            LengthOperations.Parse(stockText, unit, allowZero: false),
            LengthOperations.Parse(bladeText, unit, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.Parse(remnantText, unit, allowZero: true),
            LengthOperations.Parse(startTrimText, unit, allowZero: true),
            LengthOperations.Parse(endTrimText, unit, allowZero: true),
            ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd,
            OptimizationObjective.WasteThenBars);
        var requestedLimits = new RequestedExecutionLimits(250_000, TimeSpan.FromSeconds(5));
        var controller = new SettingsDraftController(ServerLimits.Default);

        var snapshot = controller.ApplyValidated(settings, requestedLimits);

        Assert.True(snapshot.IsValid);
        Assert.Equal(unitSymbol, snapshot.Values.Unit);
        Assert.Equal(stockText, snapshot.Values.StockLength);
        Assert.Equal(bladeText, snapshot.Values.BladeWidth);
        Assert.Equal(startTrimText, snapshot.Values.StartTrim);
        Assert.Equal(endTrimText, snapshot.Values.EndTrim);
        Assert.Equal(remnantText, snapshot.Values.MinReusableRemnant);
        Assert.Equal("ActualCut", snapshot.Values.KerfAccountingMode);
        Assert.Equal("AllowPartialKerfAtStockEnd", snapshot.Values.ActualCutBoundaryPolicy);
        Assert.Equal("WasteThenBars", snapshot.Values.Objective);
        Assert.Equal("250000", snapshot.Values.RequestedCandidateEvaluations);
        Assert.Equal("00:00:05", snapshot.Values.RequestedExecutionTime);
        Assert.Empty(PortableSettingsValidator.ValidateForExport(
            new PortableSettingsSnapshot(snapshot.ValidatedDraft!.Settings, snapshot.ValidatedDraft.RequestedLimits),
            controller.ServerLimits));
    }

    [Fact]
    public void ApplyValidated_clears_previous_requested_limits_when_omitted()
    {
        var controller = new SettingsDraftController(ServerLimits.Default);
        var initialSettings = CreateDefaultMmSettings();
        controller.ApplyValidated(initialSettings, new RequestedExecutionLimits(100_000, TimeSpan.FromSeconds(3)));
        Assert.Equal("100000", controller.Current.Values.RequestedCandidateEvaluations);
        Assert.Equal("00:00:03", controller.Current.Values.RequestedExecutionTime);

        var updated = controller.ApplyValidated(initialSettings, requestedLimits: null);

        Assert.True(updated.IsValid);
        Assert.Equal(string.Empty, updated.Values.RequestedCandidateEvaluations);
        Assert.Equal(string.Empty, updated.Values.RequestedExecutionTime);
        Assert.Null(updated.ValidatedDraft!.RequestedLimits);
        Assert.Equal(ServerLimits.Default.MaximumCandidateEvaluations, updated.ValidatedDraft.EffectiveLimits.CandidateEvaluations);
        Assert.Equal(ServerLimits.Default.MaximumExecutionTime, updated.ValidatedDraft.EffectiveLimits.ExecutionTime);
    }

    [Fact]
    public void ApplyValidated_retains_approved_defaults_from_minimal_snapshot()
    {
        var controller = new SettingsDraftController(ServerLimits.Default);
        var minimal = CreateDefaultMmSettings();

        var snapshot = controller.ApplyValidated(minimal);

        Assert.True(snapshot.IsValid);
        Assert.Equal("RequireFullKerf", snapshot.Values.ActualCutBoundaryPolicy);
        Assert.Equal("0", snapshot.Values.StartTrim);
        Assert.Equal("0", snapshot.Values.EndTrim);
        Assert.Equal("BarsThenWaste", snapshot.Values.Objective);
    }

    [Fact]
    public void Failed_export_validation_does_not_mutate_active_draft()
    {
        var stricterLimits = new ServerLimits(DemandLimits.Default, 50_000, TimeSpan.FromSeconds(2));
        var controller = new SettingsDraftController(stricterLimits);
        var before = controller.ApplyValidated(CreateDefaultMmSettings());
        var revisionBefore = before.InputRevision;

        var oversizedSnapshot = new PortableSettingsSnapshot(
            CreateDefaultMmSettings(),
            new RequestedExecutionLimits(60_000, TimeSpan.FromSeconds(5)));
        var errors = PortableSettingsValidator.ValidateForExport(oversizedSnapshot, stricterLimits);

        Assert.Contains(errors, error =>
            error.Field == "requestedLimits.candidateEvaluations"
            && error.Code == PortableSettingsErrorCodes.LimitExceeded);
        Assert.Contains(errors, error =>
            error.Field == "requestedLimits.executionTime"
            && error.Code == PortableSettingsErrorCodes.LimitExceeded);
        Assert.Equal(revisionBefore, controller.InputRevision);
        Assert.Equal(before.Values, controller.Current.Values);
        Assert.True(controller.IsValid);
    }

    private static CuttingSettings CreateDefaultMmSettings()
    {
        return new CuttingSettings(
            LengthUnit.Millimeter,
            LengthOperations.Parse("6000", LengthUnit.Millimeter, allowZero: false),
            LengthOperations.Parse("3.2", LengthUnit.Millimeter, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.Parse("150", LengthUnit.Millimeter, allowZero: true));
    }

    private static LengthUnit ResolveUnit(string symbol)
    {
        return symbol switch
        {
            "mm" => LengthUnit.Millimeter,
            "cm" => LengthUnit.Centimeter,
            "m" => LengthUnit.Meter,
            _ => throw new ArgumentOutOfRangeException(nameof(symbol), symbol, "Unsupported metric unit.")
        };
    }
}
