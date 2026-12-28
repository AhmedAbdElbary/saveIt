using System.Text;
using CuttingOptimizer.Application.Configuration;
using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;
using CuttingOptimizer.Infrastructure.Configuration;

namespace CuttingOptimizer.IntegrationTests;

public class PortableSettingsJsonSerializerTests
{
    private readonly PortableSettingsJsonSerializer _serializer = new();

    private const string V1Json = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "6000",
          "bladeWidth": "3.2",
          "kerfAccountingMode": "ActualCut",
          "minReusableRemnant": "150"
        }
        """;

    private const string V2CanonicalJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "6000",
          "bladeWidth": "3.2",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "RequireFullKerf",
          "startTrim": "0",
          "endTrim": "0",
          "minReusableRemnant": "150",
          "objective": "BarsThenWaste"
        }
        """;

    private const string V3FullJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "6000",
          "bladeWidth": "3.2",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
          "startTrim": "5",
          "endTrim": "7.5",
          "minReusableRemnant": "150",
          "objective": "WasteThenBars",
          "requestedLimits": {
            "candidateEvaluations": 250000,
            "executionTime": "00:00:05"
          }
        }
        """;

    private const string V4CmJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "cm",
          "stockLength": "600",
          "bladeWidth": "0.32",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
          "startTrim": "0.5",
          "endTrim": "0.75",
          "minReusableRemnant": "15",
          "objective": "WasteThenBars"
        }
        """;

    private const string V5MJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "m",
          "stockLength": "6",
          "bladeWidth": "0.0032",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
          "startTrim": "0.005",
          "endTrim": "0.0075",
          "minReusableRemnant": "0.15",
          "objective": "WasteThenBars"
        }
        """;

    private const string V6ConservativeJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "100",
          "bladeWidth": "0",
          "kerfAccountingMode": "ConservativePerPiece",
          "minReusableRemnant": "0"
        }
        """;

    private const string V7BoundariesJson = """
        {
          "schemaVersion": 1,
          "format": "cutting-optimizer-settings",
          "unit": "mm",
          "stockLength": "10000000",
          "bladeWidth": "0.000625",
          "kerfAccountingMode": "ActualCut",
          "actualCutBoundaryPolicy": "RequireFullKerf",
          "startTrim": "0",
          "endTrim": "0",
          "minReusableRemnant": "0.000625",
          "objective": "BarsThenWaste"
        }
        """;

    [Fact]
    public void V1_imports_defaults_and_exports_exact_V2_canonical_lf_without_bom()
    {
        var importResult = _serializer.Import(ToUtf8(V1Json));
        Assert.True(importResult.IsSuccess);
        var snapshot = importResult.Value!;

        Assert.Equal(LengthUnit.Millimeter, snapshot.Settings.Unit);
        Assert.Equal(9_600_000L, snapshot.Settings.StockLength.InternalValue);
        Assert.Equal(5_120L, snapshot.Settings.BladeWidth.InternalValue);
        Assert.Equal(KerfAccountingMode.ActualCut, snapshot.Settings.KerfAccountingMode);
        Assert.Equal(ActualCutBoundaryPolicy.RequireFullKerf, snapshot.Settings.BoundaryPolicy);
        Assert.Equal(0L, snapshot.Settings.StartTrim.InternalValue);
        Assert.Equal(0L, snapshot.Settings.EndTrim.InternalValue);
        Assert.Equal(240_000L, snapshot.Settings.MinimumReusableLength.InternalValue);
        Assert.Equal(OptimizationObjective.BarsThenWaste, snapshot.Settings.Objective);
        Assert.Null(snapshot.RequestedLimits);

        var exportResult = _serializer.Export(snapshot);
        Assert.True(exportResult.IsSuccess);
        var exportedBytes = exportResult.Value!;
        AssertNoBom(exportedBytes);

        var exportedText = Encoding.UTF8.GetString(exportedBytes);
        Assert.DoesNotContain("\r", exportedText, StringComparison.Ordinal);
        Assert.Equal(NormalizeToLf(V2CanonicalJson), exportedText);
    }

    [Fact]
    public void V2_imports_and_round_trips_identically()
    {
        var result = _serializer.Import(ToUtf8(V2CanonicalJson));
        Assert.True(result.IsSuccess);
        var export = _serializer.Export(result.Value!);
        Assert.True(export.IsSuccess);
        Assert.Equal(NormalizeToLf(V2CanonicalJson), Encoding.UTF8.GetString(export.Value!));
    }

    [Fact]
    public void V3_V4_V5_share_exact_internal_values_and_round_trip_in_declared_units()
    {
        var v3 = _serializer.Import(ToUtf8(V3FullJson));
        var v4 = _serializer.Import(ToUtf8(V4CmJson));
        var v5 = _serializer.Import(ToUtf8(V5MJson));

        Assert.True(v3.IsSuccess);
        Assert.True(v4.IsSuccess);
        Assert.True(v5.IsSuccess);

        Assert.NotNull(v3.Value!.RequestedLimits);
        Assert.Equal(250_000L, v3.Value.RequestedLimits!.CandidateEvaluations);
        Assert.Equal(TimeSpan.FromSeconds(5), v3.Value.RequestedLimits.ExecutionTime);
        Assert.Null(v4.Value!.RequestedLimits);
        Assert.Null(v5.Value!.RequestedLimits);

        foreach (var snapshot in new[] { v3.Value, v4.Value, v5.Value })
        {
            Assert.Equal(9_600_000L, snapshot.Settings.StockLength.InternalValue);
            Assert.Equal(5_120L, snapshot.Settings.BladeWidth.InternalValue);
            Assert.Equal(8_000L, snapshot.Settings.StartTrim.InternalValue);
            Assert.Equal(12_000L, snapshot.Settings.EndTrim.InternalValue);
            Assert.Equal(240_000L, snapshot.Settings.MinimumReusableLength.InternalValue);
            Assert.Equal(ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd, snapshot.Settings.BoundaryPolicy);
            Assert.Equal(OptimizationObjective.WasteThenBars, snapshot.Settings.Objective);
        }

        Assert.Equal(NormalizeToLf(V3FullJson), Encoding.UTF8.GetString(_serializer.Export(v3.Value).Value!));
        Assert.Equal(NormalizeToLf(V4CmJson), Encoding.UTF8.GetString(_serializer.Export(v4.Value).Value!));
        Assert.Equal(NormalizeToLf(V5MJson), Encoding.UTF8.GetString(_serializer.Export(v5.Value).Value!));
    }

    [Fact]
    public void V6_and_V7_import_and_export_exact_boundary_values()
    {
        var v6 = _serializer.Import(ToUtf8(V6ConservativeJson));
        Assert.True(v6.IsSuccess);
        Assert.Equal(KerfAccountingMode.ConservativePerPiece, v6.Value!.Settings.KerfAccountingMode);
        Assert.Equal(ActualCutBoundaryPolicy.RequireFullKerf, v6.Value.Settings.BoundaryPolicy);
        Assert.Equal(0L, v6.Value.Settings.BladeWidth.InternalValue);
        Assert.Equal(0L, v6.Value.Settings.MinimumReusableLength.InternalValue);

        var v7 = _serializer.Import(ToUtf8(V7BoundariesJson));
        Assert.True(v7.IsSuccess);
        Assert.Equal(LengthOperations.MaxInternalUnits, v7.Value!.Settings.StockLength.InternalValue);
        Assert.Equal(1L, v7.Value.Settings.BladeWidth.InternalValue);
        Assert.Equal(1L, v7.Value.Settings.MinimumReusableLength.InternalValue);
        Assert.Equal(NormalizeToLf(V7BoundariesJson), Encoding.UTF8.GetString(_serializer.Export(v7.Value).Value!));
    }

    [Fact]
    public void Import_allows_unit_after_length_fields()
    {
        const string reordered = """
            {
              "stockLength": "600",
              "bladeWidth": "0.32",
              "minReusableRemnant": "15",
              "kerfAccountingMode": "ActualCut",
              "format": "cutting-optimizer-settings",
              "schemaVersion": 1,
              "unit": "cm"
            }
            """;

        var result = _serializer.Import(ToUtf8(reordered));
        Assert.True(result.IsSuccess);
        Assert.Equal(LengthUnit.Centimeter, result.Value!.Settings.Unit);
        Assert.Equal(9_600_000L, result.Value.Settings.StockLength.InternalValue);
    }

    [Fact]
    public void Export_formats_lengths_using_settings_unit_even_when_length_display_unit_differs()
    {
        var cmStock = LengthOperations.Parse("600", LengthUnit.Centimeter, allowZero: false);
        var mBlade = LengthOperations.Parse("0.0032", LengthUnit.Meter, allowZero: true);
        var settings = new CuttingSettings(
            unit: LengthUnit.Millimeter,
            stockLength: cmStock,
            bladeWidth: mBlade,
            kerfAccountingMode: KerfAccountingMode.ActualCut,
            minimumReusableLength: LengthOperations.Parse("15", LengthUnit.Centimeter, allowZero: true));

        var export = _serializer.Export(new PortableSettingsSnapshot(settings));
        Assert.True(export.IsSuccess);
        Assert.Equal(NormalizeToLf(V2CanonicalJson), Encoding.UTF8.GetString(export.Value!));
    }

    [Fact]
    public void Export_rejects_invalid_snapshot_and_enforces_explicit_server_limits_only()
    {
        var invalidPolicy = new CuttingSettings(
            LengthUnit.Millimeter,
            LengthOperations.Parse("6000", LengthUnit.Millimeter, false),
            LengthOperations.Parse("3", LengthUnit.Millimeter, true),
            KerfAccountingMode.ConservativePerPiece,
            LengthOperations.Parse("150", LengthUnit.Millimeter, true),
            boundaryPolicy: ActualCutBoundaryPolicy.AllowPartialKerfAtStockEnd);
        var invalidExport = _serializer.Export(new PortableSettingsSnapshot(invalidPolicy));
        Assert.False(invalidExport.IsSuccess);
        AssertError(invalidExport.Errors, "actualCutBoundaryPolicy", PortableSettingsErrorCodes.IncompatiblePolicy);

        var baseSnapshot = _serializer.Import(ToUtf8(V1Json)).Value!;
        var largeLimits = new PortableSettingsSnapshot(
            baseSnapshot.Settings,
            new RequestedExecutionLimits(2_000_000, TimeSpan.FromDays(1)));

        var unrestrictedExport = _serializer.Export(largeLimits);
        Assert.True(unrestrictedExport.IsSuccess);
        Assert.Contains("\"executionTime\": \"1.00:00:00\"", Encoding.UTF8.GetString(unrestrictedExport.Value!), StringComparison.Ordinal);

        var restrictedExport = _serializer.Export(largeLimits, ServerLimits.Default);
        Assert.False(restrictedExport.IsSuccess);
        AssertError(restrictedExport.Errors, "requestedLimits.candidateEvaluations", PortableSettingsErrorCodes.LimitExceeded);
        AssertError(restrictedExport.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.LimitExceeded);
    }

    [Fact]
    public void I1_comment_is_rejected_as_invalid_json()
    {
        const string json = """
            {
              // comments are not allowed in strict portable JSON
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);
    }

    [Fact]
    public void I2_trailing_comma_is_rejected_as_invalid_json()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150",
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);
    }

    [Fact]
    public void I3_non_object_root_is_rejected_as_invalid_json()
    {
        var result = _serializer.Import(ToUtf8("[]"));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);
    }

    [Fact]
    public void I4_duplicate_property_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "stockLength": "5000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "stockLength", PortableSettingsErrorCodes.DuplicateProperty);
    }

    [Fact]
    public void I5_future_schema_version_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 2,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "schemaVersion", PortableSettingsErrorCodes.UnsupportedSchemaVersion);
    }

    [Fact]
    public void I6_non_integer_schema_version_string_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": "1",
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "schemaVersion", PortableSettingsErrorCodes.InvalidFormat);
    }

    [Fact]
    public void I7_wrong_format_discriminator_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-job",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "format", PortableSettingsErrorCodes.InvalidFormat);
    }

    [Fact]
    public void I8_excluded_job_data_is_rejected_as_unknown_property()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "material": "Aluminum",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150",
              "demand": [
                {
                  "lineId": "L1",
                  "length": "1000",
                  "quantity": 2
                }
              ]
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "material", PortableSettingsErrorCodes.UnknownProperty);
        AssertError(result.Errors, "demand", PortableSettingsErrorCodes.UnknownProperty);
    }

    [Fact]
    public void I9_excluded_server_ceiling_and_owner_are_rejected_as_unknown_property()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150",
              "ownerId": "client-override",
              "maximumDemandRows": 50000
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "ownerId", PortableSettingsErrorCodes.UnknownProperty);
        AssertError(result.Errors, "maximumDemandRows", PortableSettingsErrorCodes.UnknownProperty);
    }

    [Fact]
    public void I10_wrong_property_casing_reports_unknown_and_required()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "StockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "StockLength", PortableSettingsErrorCodes.UnknownProperty);
        AssertError(result.Errors, "stockLength", PortableSettingsErrorCodes.Required);
    }

    [Fact]
    public void I11_explicit_null_on_optional_field_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "startTrim": null,
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "startTrim", PortableSettingsErrorCodes.InvalidFormat);
    }

    [Fact]
    public void I12_missing_required_field_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "minReusableRemnant", PortableSettingsErrorCodes.Required);
    }

    [Fact]
    public void I13_incompatible_kerf_mode_and_boundary_policy_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ConservativePerPiece",
              "actualCutBoundaryPolicy": "AllowPartialKerfAtStockEnd",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "actualCutBoundaryPolicy", PortableSettingsErrorCodes.IncompatiblePolicy);
    }

    [Fact]
    public void I14_numeric_length_instead_of_decimal_string_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": 3,
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "bladeWidth", PortableSettingsErrorCodes.InvalidFormat);
    }

    [Fact]
    public void I15_off_grid_precision_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "0.001",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "bladeWidth", PortableSettingsErrorCodes.InvalidLengthPrecision);
    }

    [Fact]
    public void I16_excess_fractional_digits_including_trailing_zero_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3.0000000",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "bladeWidth", PortableSettingsErrorCodes.InvalidLengthPrecision);
    }

    [Fact]
    public void I17_length_exceeding_10km_maximum_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "10000001",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "stockLength", PortableSettingsErrorCodes.OutOfRange);
    }

    [Fact]
    public void I18_combined_trims_exceeding_stock_length_is_rejected_at_root()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "100",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "startTrim": "60",
              "endTrim": "41",
              "minReusableRemnant": "10"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, string.Empty, PortableSettingsErrorCodes.OutOfRange);
    }

    [Fact]
    public void I19_partial_requested_limits_object_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150",
              "requestedLimits": {
                "candidateEvaluations": 250000
              }
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.Required);
    }

    [Fact]
    public void I20_malformed_execution_time_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150",
              "requestedLimits": {
                "candidateEvaluations": 250000,
                "executionTime": "5 seconds"
              }
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.InvalidFormat);
    }

    [Fact]
    public void I21_unsupported_unit_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "in",
              "stockLength": "240",
              "bladeWidth": "0.125",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "6"
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "unit", PortableSettingsErrorCodes.UnsupportedEnumValue);
    }

    [Fact]
    public void Payload_size_boundary_accepts_1MiB_and_rejects_1MiB_plus_one()
    {
        var baseBytes = ToUtf8(V1Json);
        var exactCap = new byte[PortableSettingsConstants.MaxFileSizeBytes];
        Array.Fill(exactCap, (byte)' ');
        baseBytes.CopyTo(exactCap, 0);

        var ok = _serializer.Import(exactCap);
        Assert.True(ok.IsSuccess);

        var overCap = new byte[PortableSettingsConstants.MaxFileSizeBytes + 1];
        Array.Fill(overCap, (byte)' ');
        baseBytes.CopyTo(overCap, 0);

        var rejected = _serializer.Import(overCap);
        Assert.False(rejected.IsSuccess);
        AssertError(rejected.Errors, string.Empty, PortableSettingsErrorCodes.PayloadTooLarge);
    }

    [Fact]
    public void Leading_utf8_bom_and_invalid_utf8_and_invalid_surrogate_are_rejected()
    {
        var v1Bytes = ToUtf8(V1Json);
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(v1Bytes).ToArray();
        var bomResult = _serializer.Import(withBom);
        Assert.False(bomResult.IsSuccess);
        AssertError(bomResult.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);

        var invalidUtf8 = v1Bytes.Concat(new byte[] { 0xFF, 0xFE }).ToArray();
        var utf8Result = _serializer.Import(invalidUtf8);
        Assert.False(utf8Result.IsSuccess);
        AssertError(utf8Result.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);

        var invalidSurrogate = ToUtf8(V1Json.Replace("\"mm\"", "\"\\uD800\"", StringComparison.Ordinal));
        var surrogateResult = _serializer.Import(invalidSurrogate);
        Assert.False(surrogateResult.IsSuccess);
        AssertError(surrogateResult.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);
    }

    [Fact]
    public void Empty_whitespace_trailing_garbage_and_depth_over_32_are_rejected()
    {
        AssertError(_serializer.Import(Array.Empty<byte>()).Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);
        AssertError(_serializer.Import(ToUtf8("   \n\t  ")).Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);

        var trailing = _serializer.Import(ToUtf8(V1Json + " {}"));
        Assert.False(trailing.IsSuccess);
        AssertError(trailing.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);

        var nestedOpen = new string('{', 33);
        var sb = new StringBuilder();
        sb.Append("{\"extra\":");
        for (var i = 0; i < 32; i++)
        {
            sb.Append("{\"a\":");
        }

        sb.Append('1');
        sb.Append('}', 32);
        sb.Append('}');
        Assert.True(nestedOpen.Length == 33);

        var deepResult = _serializer.Import(ToUtf8(sb.ToString()));
        Assert.False(deepResult.IsSuccess);
        AssertError(deepResult.Errors, string.Empty, PortableSettingsErrorCodes.InvalidJson);
    }

    [Fact]
    public void Duplicate_property_inside_unknown_nested_object_is_rejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "format": "cutting-optimizer-settings",
              "unit": "mm",
              "stockLength": "6000",
              "bladeWidth": "3",
              "kerfAccountingMode": "ActualCut",
              "minReusableRemnant": "150",
              "extra": {
                "dup": 1,
                "dup": 2
              }
            }
            """;

        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "extra", PortableSettingsErrorCodes.UnknownProperty);
        AssertError(result.Errors, "extra.dup", PortableSettingsErrorCodes.DuplicateProperty);
    }

    [Fact]
    public void Nested_duplicate_amplification_under_1MiB_is_bounded_and_rejected()
    {
        var largeKey = new string('k', 500_000);
        var builder = new StringBuilder(990_000);
        builder.Append("{\"");
        builder.Append(largeKey);
        builder.Append("\":{\"d\":0");
        for (var i = 0; i < 80_000; i++)
        {
            builder.Append(",\"d\":0");
        }

        builder.Append("}}");
        var payload = Encoding.UTF8.GetBytes(builder.ToString());
        Assert.True(payload.Length <= PortableSettingsConstants.MaxFileSizeBytes);

        var result = _serializer.Import(payload);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Code == PortableSettingsErrorCodes.UnknownProperty);
        Assert.Contains(result.Errors, error => error.Code == PortableSettingsErrorCodes.DuplicateProperty);
        Assert.True(result.Errors.Count <= 64);
        Assert.All(result.Errors, error =>
        {
            Assert.True(error.Field.Length <= 256);
            Assert.True(error.Message.Length <= 512);
        });
        var totalChars = result.Errors.Sum(error => error.Field.Length + error.Code.Length + error.Message.Length);
        Assert.True(totalChars <= 16_384);
    }

    [Fact]
    public void Unknown_large_key_with_many_array_scalars_under_1MiB_is_rejected_without_path_amplification()
    {
        var largeKey = new string('a', 524_288);
        var builder = new StringBuilder(1_048_576);
        builder.Append("{\"");
        builder.Append(largeKey);
        builder.Append("\":[0");
        for (var i = 0; i < 250_000; i++)
        {
            builder.Append(",0");
        }

        builder.Append("]}");
        var payload = Encoding.UTF8.GetBytes(builder.ToString());
        Assert.True(payload.Length <= PortableSettingsConstants.MaxFileSizeBytes);

        var result = _serializer.Import(payload);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, error => error.Code == PortableSettingsErrorCodes.UnknownProperty);
        Assert.True(result.Errors.Count <= 64);
        Assert.All(result.Errors, error =>
        {
            Assert.True(error.Field.Length <= 256);
            Assert.True(error.Message.Length <= 512);
        });
    }

    [Fact]
    public void Export_rejects_undefined_enum_values_with_unsupported_enum_value_code()
    {
        var invalidEnums = new CuttingSettings(
            unit: LengthUnit.Millimeter,
            stockLength: LengthOperations.Parse("6000", LengthUnit.Millimeter, allowZero: false),
            bladeWidth: LengthOperations.Parse("3", LengthUnit.Millimeter, allowZero: true),
            kerfAccountingMode: (KerfAccountingMode)999,
            minimumReusableLength: LengthOperations.Parse("150", LengthUnit.Millimeter, allowZero: true),
            boundaryPolicy: (ActualCutBoundaryPolicy)999,
            objective: (OptimizationObjective)999);

        var result = _serializer.Export(new PortableSettingsSnapshot(invalidEnums));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "kerfAccountingMode", PortableSettingsErrorCodes.UnsupportedEnumValue);
        AssertError(result.Errors, "actualCutBoundaryPolicy", PortableSettingsErrorCodes.UnsupportedEnumValue);
        AssertError(result.Errors, "objective", PortableSettingsErrorCodes.UnsupportedEnumValue);
    }

    [Theory]
    [InlineData("1.0", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("1e0", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("true", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("null", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("0", PortableSettingsErrorCodes.UnsupportedSchemaVersion)]
    [InlineData("-1", PortableSettingsErrorCodes.UnsupportedSchemaVersion)]
    [InlineData("99999999999999999999", PortableSettingsErrorCodes.UnsupportedSchemaVersion)]
    public void Schema_version_edge_cases_report_exact_error_codes(string rawVersion, string expectedCode)
    {
        var json = V1Json.Replace("\"schemaVersion\": 1", $"\"schemaVersion\": {rawVersion}", StringComparison.Ordinal);
        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "schemaVersion", expectedCode);
    }

    [Fact]
    public void Requested_limits_null_empty_unknown_and_server_ceiling_violations_are_rejected_without_clamping()
    {
        var nullLimits = V1Json.Replace(
            "\"minReusableRemnant\": \"150\"",
            "\"minReusableRemnant\": \"150\",\n  \"requestedLimits\": null",
            StringComparison.Ordinal);
        AssertError(_serializer.Import(ToUtf8(nullLimits)).Errors, "requestedLimits", PortableSettingsErrorCodes.InvalidFormat);

        var emptyLimits = V1Json.Replace(
            "\"minReusableRemnant\": \"150\"",
            "\"minReusableRemnant\": \"150\",\n  \"requestedLimits\": {}",
            StringComparison.Ordinal);
        var emptyResult = _serializer.Import(ToUtf8(emptyLimits));
        AssertError(emptyResult.Errors, "requestedLimits.candidateEvaluations", PortableSettingsErrorCodes.Required);
        AssertError(emptyResult.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.Required);

        var unknownChild = V3FullJson.Replace(
            "\"executionTime\": \"00:00:05\"",
            "\"executionTime\": \"00:00:05\",\n    \"maximumExecutionTime\": \"00:00:10\"",
            StringComparison.Ordinal);
        AssertError(_serializer.Import(ToUtf8(unknownChild)).Errors, "requestedLimits.maximumExecutionTime", PortableSettingsErrorCodes.UnknownProperty);

        var customCeilings = new ServerLimits(DemandLimits.Default, maximumCandidateEvaluations: 100_000, maximumExecutionTime: TimeSpan.FromSeconds(3));
        var overCeilings = _serializer.Import(ToUtf8(V3FullJson), customCeilings);
        Assert.False(overCeilings.IsSuccess);
        AssertError(overCeilings.Errors, "requestedLimits.candidateEvaluations", PortableSettingsErrorCodes.LimitExceeded);
        AssertError(overCeilings.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.LimitExceeded);
    }

    [Theory]
    [InlineData("0", PortableSettingsErrorCodes.OutOfRange)]
    [InlineData("-5", PortableSettingsErrorCodes.OutOfRange)]
    [InlineData("250.0", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("1e5", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("\"250\"", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("null", PortableSettingsErrorCodes.InvalidFormat)]
    [InlineData("99999999999999999999", PortableSettingsErrorCodes.OutOfRange)]
    public void Candidate_evaluations_edge_cases_report_exact_error_codes(string rawValue, string expectedCode)
    {
        var json = V3FullJson.Replace("\"candidateEvaluations\": 250000", $"\"candidateEvaluations\": {rawValue}", StringComparison.Ordinal);
        var result = _serializer.Import(ToUtf8(json));
        Assert.False(result.IsSuccess);
        AssertError(result.Errors, "requestedLimits.candidateEvaluations", expectedCode);
    }

    [Fact]
    public void Execution_time_supports_days_and_fractional_seconds_and_rejects_zero_signs_and_whitespace()
    {
        var fractional = V3FullJson.Replace("\"00:00:05\"", "\"00:00:02.5000000\"", StringComparison.Ordinal);
        var fractionalResult = _serializer.Import(ToUtf8(fractional));
        Assert.True(fractionalResult.IsSuccess);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), fractionalResult.Value!.RequestedLimits!.ExecutionTime);

        var oneDay = V3FullJson.Replace("\"00:00:05\"", "\"1.00:00:00\"", StringComparison.Ordinal);
        var defaultRejected = _serializer.Import(ToUtf8(oneDay));
        Assert.False(defaultRejected.IsSuccess);
        AssertError(defaultRejected.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.LimitExceeded);

        var dayLimit = new ServerLimits(DemandLimits.Default, 1_000_000, TimeSpan.FromDays(2));
        var oneDayAccepted = _serializer.Import(ToUtf8(oneDay), dayLimit);
        Assert.True(oneDayAccepted.IsSuccess);
        Assert.Equal(TimeSpan.FromDays(1), oneDayAccepted.Value!.RequestedLimits!.ExecutionTime);

        AssertError(
            _serializer.Import(ToUtf8(V3FullJson.Replace("\"00:00:05\"", "\"00:00:00\"", StringComparison.Ordinal))).Errors,
            "requestedLimits.executionTime",
            PortableSettingsErrorCodes.OutOfRange);

        foreach (var bad in new[] { "-00:00:05", "+00:00:05", " 00:00:05", "00:00:05 ", "00:00:05\n", "0:0:5", "00:60:00", "24:00:00" })
        {
            var json = V3FullJson.Replace("\"00:00:05\"", $"\"{bad.Replace("\n", "\\n", StringComparison.Ordinal)}\"", StringComparison.Ordinal);
            var badResult = _serializer.Import(ToUtf8(json));
            Assert.False(badResult.IsSuccess);
            AssertError(badResult.Errors, "requestedLimits.executionTime", PortableSettingsErrorCodes.InvalidFormat);
        }
    }

    [Fact]
    public void Stock_length_zero_and_enum_casing_or_numeric_errors_are_rejected()
    {
        var zeroStock = V1Json.Replace("\"stockLength\": \"6000\"", "\"stockLength\": \"0\"", StringComparison.Ordinal);
        AssertError(_serializer.Import(ToUtf8(zeroStock)).Errors, "stockLength", PortableSettingsErrorCodes.OutOfRange);

        var upperUnit = V1Json.Replace("\"unit\": \"mm\"", "\"unit\": \"MM\"", StringComparison.Ordinal);
        AssertError(_serializer.Import(ToUtf8(upperUnit)).Errors, "unit", PortableSettingsErrorCodes.UnsupportedEnumValue);

        var numericEnum = V1Json.Replace("\"kerfAccountingMode\": \"ActualCut\"", "\"kerfAccountingMode\": 0", StringComparison.Ordinal);
        AssertError(_serializer.Import(ToUtf8(numericEnum)).Errors, "kerfAccountingMode", PortableSettingsErrorCodes.InvalidFormat);

        var lowerEnum = V1Json.Replace("\"kerfAccountingMode\": \"ActualCut\"", "\"kerfAccountingMode\": \"actualCut\"", StringComparison.Ordinal);
        AssertError(_serializer.Import(ToUtf8(lowerEnum)).Errors, "kerfAccountingMode", PortableSettingsErrorCodes.UnsupportedEnumValue);
    }

    [Fact]
    public async Task ImportAsync_reads_valid_non_seekable_stream_and_stops_immediately_above_1MiB()
    {
        await using var validStream = new NonSeekableReadStream(ToUtf8(V1Json));
        var valid = await _serializer.ImportAsync(validStream);
        Assert.True(valid.IsSuccess);
        Assert.Equal(9_600_000L, valid.Value!.Settings.StockLength.InternalValue);

        var hugeLength = PortableSettingsConstants.MaxFileSizeBytes + 500_000;
        await using var oversizeStream = new NonSeekableReadStream(new byte[hugeLength], failAfterBytes: PortableSettingsConstants.MaxFileSizeBytes + 1);
        var rejected = await _serializer.ImportAsync(oversizeStream);
        Assert.False(rejected.IsSuccess);
        AssertError(rejected.Errors, string.Empty, PortableSettingsErrorCodes.PayloadTooLarge);
        Assert.True(oversizeStream.TotalBytesRead <= PortableSettingsConstants.MaxFileSizeBytes + 1);
    }

    [Fact]
    public async Task ImportAsync_honors_cancellation_token()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await using var stream = new NonSeekableReadStream(ToUtf8(V1Json));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await _serializer.ImportAsync(stream, cancellationToken: cts.Token);
        });
    }

    private static byte[] ToUtf8(string text)
    {
        return Encoding.UTF8.GetBytes(NormalizeToLf(text));
    }

    private static string NormalizeToLf(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void AssertNoBom(byte[] bytes)
    {
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    private static void AssertError(IReadOnlyList<SettingsFileError> errors, string expectedField, string expectedCode)
    {
        Assert.Contains(errors, error =>
            string.Equals(error.Field, expectedField, StringComparison.Ordinal)
            && string.Equals(error.Code, expectedCode, StringComparison.Ordinal));
    }

    private sealed class NonSeekableReadStream(byte[] data, int? failAfterBytes = null) : Stream
    {
        private int _position;

        public int TotalBytesRead
        {
            get
            {
                return _position;
            }
        }

        public override bool CanRead
        {
            get
            {
                return true;
            }
        }

        public override bool CanSeek
        {
            get
            {
                return false;
            }
        }

        public override bool CanWrite
        {
            get
            {
                return false;
            }
        }

        public override long Length
        {
            get
            {
                throw new NotSupportedException("Stream.Length must not be relied upon.");
            }
        }

        public override long Position
        {
            get
            {
                throw new NotSupportedException();
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            var remaining = data.Length - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            var toCopy = Math.Min(buffer.Length, remaining);
            if (failAfterBytes.HasValue && _position + toCopy > failAfterBytes.Value)
            {
                throw new InvalidOperationException($"Reader attempted to read beyond {failAfterBytes.Value} bytes.");
            }

            data.AsSpan(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
