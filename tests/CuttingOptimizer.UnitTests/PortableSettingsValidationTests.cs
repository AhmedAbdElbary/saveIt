using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Domain.Validation;

namespace CuttingOptimizer.UnitTests;

public class PortableSettingsValidationTests
{
    [Fact]
    public void SettingsFileResult_success_and_failure_preserve_immutable_snapshots()
    {
        var snapshot = CreateValidSnapshot();
        var success = SettingsFileResult<PortableSettingsSnapshot>.Success(snapshot);

        Assert.True(success.IsSuccess);
        Assert.Same(snapshot, success.Value);
        Assert.Empty(success.Errors);

        var sourceErrors = new List<SettingsFileError>
        {
            new("stockLength", PortableSettingsErrorCodes.OutOfRange, "Out of range.")
        };
        var failure = SettingsFileResult<PortableSettingsSnapshot>.Failure(sourceErrors);
        sourceErrors.Clear();

        Assert.False(failure.IsSuccess);
        Assert.Null(failure.Value);
        var error = Assert.Single(failure.Errors);
        Assert.Equal("stockLength", error.Field);
        Assert.Equal(PortableSettingsErrorCodes.OutOfRange, error.Code);
    }

    [Fact]
    public void SettingsFileResult_failure_rejects_empty_or_null_error_entries()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            SettingsFileResult<PortableSettingsSnapshot>.Failure(Array.Empty<SettingsFileError>());
        });

        Assert.Throws<ArgumentException>(() =>
        {
            SettingsFileResult<PortableSettingsSnapshot>.Failure([null!]);
        });
    }

    [Fact]
    public void ValidateForExport_accepts_valid_snapshot_with_or_without_requested_limits()
    {
        var withoutLimits = CreateValidSnapshot();
        Assert.Empty(PortableSettingsValidator.ValidateForExport(withoutLimits));

        var withLimits = CreateValidSnapshot(
            requestedLimits: new RequestedExecutionLimits(250_000, TimeSpan.FromSeconds(5)));
        Assert.Empty(PortableSettingsValidator.ValidateForExport(withLimits, ServerLimits.Default));
    }

    [Fact]
    public void ValidateForExport_rejects_null_snapshot_and_missing_unit()
    {
        var nullErrors = PortableSettingsValidator.ValidateForExport(null);
        var nullError = Assert.Single(nullErrors);
        Assert.Equal(string.Empty, nullError.Field);
        Assert.Equal(PortableSettingsErrorCodes.Required, nullError.Code);

        var missingUnitSettings = new CuttingSettings(
            unit: null,
            stockLength: Mm("6000"),
            bladeWidth: Mm("3"),
            kerfAccountingMode: KerfAccountingMode.ActualCut,
            minimumReusableLength: Mm("150"));
        var unitErrors = PortableSettingsValidator.ValidateForExport(
            new PortableSettingsSnapshot(missingUnitSettings));

        Assert.Contains(unitErrors, e =>
            e.Field == "unit" && e.Code == PortableSettingsErrorCodes.Required);
    }

    [Fact]
    public void ValidateForExport_maps_incompatible_policy_and_combined_trims()
    {
        var incompatible = new CuttingSettings(
            unit: LengthUnit.Millimeter,
            stockLength: Mm("6000"),
            bladeWidth: Mm("3"),
            kerfAccountingMode: KerfAccountingMode.ConservativePerPiece,
            minimumReusableLength: Mm("150"),
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);

        var incompatibleErrors = PortableSettingsValidator.ValidateForExport(
            new PortableSettingsSnapshot(incompatible));
        var incompatibleError = Assert.Single(incompatibleErrors);
        Assert.Equal("actualCutBoundaryPolicy", incompatibleError.Field);
        Assert.Equal(PortableSettingsErrorCodes.IncompatiblePolicy, incompatibleError.Code);

        var excessiveTrims = new CuttingSettings(
            unit: LengthUnit.Millimeter,
            stockLength: Mm("100"),
            bladeWidth: Mm("3"),
            kerfAccountingMode: KerfAccountingMode.ActualCut,
            minimumReusableLength: Mm("10"),
            startTrim: Mm("60"),
            endTrim: Mm("41"));

        var trimErrors = PortableSettingsValidator.ValidateForExport(
            new PortableSettingsSnapshot(excessiveTrims));
        var trimError = Assert.Single(trimErrors);
        Assert.Equal(string.Empty, trimError.Field);
        Assert.Equal(PortableSettingsErrorCodes.OutOfRange, trimError.Code);
    }

    [Fact]
    public void ValidateForExport_checks_positivity_always_and_ceilings_only_when_server_limits_supplied()
    {
        var aboveDefault = CreateValidSnapshot(
            requestedLimits: new RequestedExecutionLimits(2_000_000, TimeSpan.FromDays(1)));

        Assert.Empty(PortableSettingsValidator.ValidateForExport(aboveDefault, serverLimits: null));

        var ceilingErrors = PortableSettingsValidator.ValidateForExport(aboveDefault, ServerLimits.Default);
        Assert.Contains(ceilingErrors, e =>
            e.Field == "requestedLimits.candidateEvaluations"
            && e.Code == PortableSettingsErrorCodes.LimitExceeded);
        Assert.Contains(ceilingErrors, e =>
            e.Field == "requestedLimits.executionTime"
            && e.Code == PortableSettingsErrorCodes.LimitExceeded);

        var nonPositive = CreateValidSnapshot(
            requestedLimits: new RequestedExecutionLimits(0, TimeSpan.Zero));
        var nonPositiveErrors = PortableSettingsValidator.ValidateForExport(nonPositive, ServerLimits.Default);
        Assert.Contains(nonPositiveErrors, e =>
            e.Field == "requestedLimits.candidateEvaluations"
            && e.Code == PortableSettingsErrorCodes.OutOfRange);
        Assert.Contains(nonPositiveErrors, e =>
            e.Field == "requestedLimits.executionTime"
            && e.Code == PortableSettingsErrorCodes.OutOfRange);
    }

    [Fact]
    public void ValidateForExport_maps_undefined_enums_to_unsupported_enum_value()
    {
        var invalidEnums = new CuttingSettings(
            unit: LengthUnit.Millimeter,
            stockLength: Mm("6000"),
            bladeWidth: Mm("3"),
            kerfAccountingMode: (KerfAccountingMode)999,
            minimumReusableLength: Mm("150"),
            boundaryPolicy: (ActualCutBoundaryPolicy)999,
            objective: (OptimizationObjective)999);

        var errors = PortableSettingsValidator.ValidateForExport(new PortableSettingsSnapshot(invalidEnums));

        Assert.Contains(errors, e =>
            e.Field == "kerfAccountingMode" && e.Code == PortableSettingsErrorCodes.UnsupportedEnumValue);
        Assert.Contains(errors, e =>
            e.Field == "actualCutBoundaryPolicy" && e.Code == PortableSettingsErrorCodes.UnsupportedEnumValue);
        Assert.Contains(errors, e =>
            e.Field == "objective" && e.Code == PortableSettingsErrorCodes.UnsupportedEnumValue);
    }

    [Fact]
    public void NormalizeDomainError_maps_domain_field_names_to_portable_contract_names()
    {
        var mapped = PortableSettingsValidator.NormalizeDomainError(
            new ValidationError("settings.minimumReusableLength", "Length must be nonnegative and within the supported range."));
        Assert.Equal("minReusableRemnant", mapped.Field);
        Assert.Equal(PortableSettingsErrorCodes.OutOfRange, mapped.Code);

        var boundary = PortableSettingsValidator.NormalizeDomainError(
            new ValidationError("settings.boundaryPolicy", "Partial kerf is incompatible with conservative accounting."));
        Assert.Equal("actualCutBoundaryPolicy", boundary.Field);
        Assert.Equal(PortableSettingsErrorCodes.IncompatiblePolicy, boundary.Code);

        var root = PortableSettingsValidator.NormalizeDomainError(
            new ValidationError("settings", "Combined trims must not exceed stock length."));
        Assert.Equal(string.Empty, root.Field);
        Assert.Equal(PortableSettingsErrorCodes.OutOfRange, root.Code);

        var customLimits = new ServerLimits(DemandLimits.Default, 100, TimeSpan.FromSeconds(2));
        var effective = EffectiveExecutionLimits.Create(new RequestedExecutionLimits(101, TimeSpan.FromSeconds(3)), customLimits);
        Assert.False(effective.IsSuccess);
        foreach (var error in effective.Errors)
        {
            var normalized = PortableSettingsValidator.NormalizeDomainError(error);
            Assert.Equal(PortableSettingsErrorCodes.LimitExceeded, normalized.Code);
        }
    }

    private static PortableSettingsSnapshot CreateValidSnapshot(
        RequestedExecutionLimits? requestedLimits = null)
    {
        var settings = new CuttingSettings(
            unit: LengthUnit.Millimeter,
            stockLength: Mm("6000"),
            bladeWidth: Mm("3.2"),
            kerfAccountingMode: KerfAccountingMode.ActualCut,
            minimumReusableLength: Mm("150"));
        return new PortableSettingsSnapshot(settings, requestedLimits);
    }

    private static Length Mm(string value)
    {
        return LengthOperations.Parse(value, LengthUnit.Millimeter, allowZero: true);
    }
}
