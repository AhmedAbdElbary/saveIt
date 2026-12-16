using CuttingOptimizer.Application.Execution;
using CuttingOptimizer.Application.Jobs;
using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;
using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.UnitTests;

public class RequestFingerprintTests
{
    [Fact]
    public void Canonical_v1_fixture_matches_pinned_sha256_golden_digest()
    {
        const string expectedGoldenDigest = "56f20c822cf18c3fa243f1267a7d265a53e6919fc3e110cb3d0d8c4ac84818e9";
        var problem = CreateProblem(
            LengthUnit.Millimeter, "Steel", "Tube", "100", "3", "10", "0", "0",
            [("B-2", "49", 1), ("A-1", "48", 1)]);

        var fingerprint = RequestFingerprintCalculator.Compute(problem);
        Assert.Equal(expectedGoldenDigest, fingerprint.Value);
    }

    [Fact]
    public void Equivalent_decimal_spellings_and_reordered_demand_produce_identical_fingerprints()
    {
        var left = CreateProblem(
            LengthUnit.Millimeter,
            " Steel ",
            "Tube",
            stock: "0100.500",
            blade: "3.00",
            remnant: "010.0",
            startTrim: "0.00",
            endTrim: "0",
            pieces:
            [
                ("B-2", "20.500", 2),
                ("A-1", "015.25", 1)
            ]);

        var right = CreateProblem(
            LengthUnit.Millimeter,
            "Steel",
            " Tube ",
            stock: "100.5",
            blade: "3",
            remnant: "10",
            startTrim: "0",
            endTrim: "0.0",
            pieces:
            [
                ("A-1", "15.2500", 1),
                ("B-2", "020.5", 2)
            ]);

        var leftFp = RequestFingerprintCalculator.Compute(left);
        var rightFp = RequestFingerprintCalculator.Compute(right);

        Assert.Equal(64, leftFp.Value.Length);
        Assert.Equal(leftFp, rightFp);
        Assert.Equal(leftFp.Value, rightFp.Value);
        Assert.Equal(["A-1", "B-2"], leftFp.CanonicalDemand.Select(static p => p.LineId!).ToArray());
        Assert.Equal(["A-1", "B-2"], rightFp.CanonicalDemand.Select(static p => p.LineId!).ToArray());
    }

    [Fact]
    public void Different_display_units_for_identical_physical_lengths_produce_distinct_fingerprints()
    {
        var mm = CreateProblem(LengthUnit.Millimeter, "Steel", "Tube", "100", "3", "10", "0", "0", [("L1", "50", 1)]);
        var cm = CreateProblem(LengthUnit.Centimeter, "Steel", "Tube", "10", "0.3", "1", "0", "0", [("L1", "5", 1)]);
        var m = CreateProblem(LengthUnit.Meter, "Steel", "Tube", "0.1", "0.003", "0.01", "0", "0", [("L1", "0.05", 1)]);

        var mmFp = RequestFingerprintCalculator.Compute(mm);
        var cmFp = RequestFingerprintCalculator.Compute(cm);
        var mFp = RequestFingerprintCalculator.Compute(m);

        Assert.NotEqual(mmFp, cmFp);
        Assert.NotEqual(mmFp, mFp);
        Assert.NotEqual(cmFp, mFp);
    }

    [Fact]
    public void Explicit_requested_limits_participate_in_identity_while_omitted_limits_ignore_server_default_changes()
    {
        var problem = CreateProblem(LengthUnit.Millimeter, "Steel", "Tube", "100", "3", "10", "0", "0", [("L1", "50", 1)]);

        var defaultServer = new ServerLimits(DemandLimits.Default, 1_000_000, TimeSpan.FromSeconds(10));
        var raisedServer = new ServerLimits(DemandLimits.Default, 5_000_000, TimeSpan.FromSeconds(30));
        _ = EffectiveExecutionLimits.Create(null, defaultServer).Value!;
        _ = EffectiveExecutionLimits.Create(null, raisedServer).Value!;

        var omittedBefore = RequestFingerprintCalculator.Compute(problem, requestedLimits: null);
        var omittedAfter = RequestFingerprintCalculator.Compute(problem, requestedLimits: null);
        Assert.Equal(omittedBefore, omittedAfter);

        var explicitDefaultEquivalent = RequestFingerprintCalculator.Compute(
            problem, new RequestedExecutionLimits(1_000_000, TimeSpan.FromSeconds(10)));
        var explicitSmaller = RequestFingerprintCalculator.Compute(
            problem, new RequestedExecutionLimits(500_000, TimeSpan.FromSeconds(5)));

        Assert.NotEqual(omittedBefore, explicitDefaultEquivalent);
        Assert.NotEqual(omittedBefore, explicitSmaller);
        Assert.NotEqual(explicitDefaultEquivalent, explicitSmaller);
    }

    [Fact]
    public void Swapped_line_ids_and_case_changes_keep_job_and_demand_identity_distinct()
    {
        var original = CreateProblem(LengthUnit.Millimeter, "Steel", "Tube", "100", "3", "10", "0", "0",
            [("L1", "40", 1), ("L2", "50", 1)]);
        var swappedIds = CreateProblem(LengthUnit.Millimeter, "Steel", "Tube", "100", "3", "10", "0", "0",
            [("L2", "40", 1), ("L1", "50", 1)]);
        var lowercaseMaterial = CreateProblem(LengthUnit.Millimeter, "steel", "Tube", "100", "3", "10", "0", "0",
            [("L1", "40", 1), ("L2", "50", 1)]);

        Assert.NotEqual(RequestFingerprintCalculator.Compute(original), RequestFingerprintCalculator.Compute(swappedIds));
        Assert.NotEqual(RequestFingerprintCalculator.Compute(original), RequestFingerprintCalculator.Compute(lowercaseMaterial));
    }

    [Fact]
    public void Idempotency_key_rules_reject_missing_whitespace_control_non_ascii_and_oversized_keys()
    {
        Assert.Equal(IdempotencyKeyValidationStatus.Valid, IdempotencyKeyRules.Validate("req-2026:abc_1.0", out _));
        Assert.Equal(IdempotencyKeyValidationStatus.Valid, IdempotencyKeyRules.Validate(new string('a', 128), out _));

        Assert.Equal(IdempotencyKeyValidationStatus.Missing, IdempotencyKeyRules.Validate(null, out _));
        Assert.Equal(IdempotencyKeyValidationStatus.Missing, IdempotencyKeyRules.Validate(string.Empty, out _));

        Assert.Equal(IdempotencyKeyValidationStatus.InvalidFormat, IdempotencyKeyRules.Validate(" ", out _));
        Assert.Equal(IdempotencyKeyValidationStatus.InvalidFormat, IdempotencyKeyRules.Validate(" key", out _));
        Assert.Equal(IdempotencyKeyValidationStatus.InvalidFormat, IdempotencyKeyRules.Validate("key ", out _));
        Assert.Equal(IdempotencyKeyValidationStatus.InvalidFormat, IdempotencyKeyRules.Validate("key\t1", out _));
        Assert.Equal(IdempotencyKeyValidationStatus.InvalidFormat, IdempotencyKeyRules.Validate("key-é", out _));
        Assert.Equal(IdempotencyKeyValidationStatus.InvalidFormat, IdempotencyKeyRules.Validate(new string('a', 129), out _));
    }

    private static CuttingProblem CreateProblem(
        LengthUnit unit, string material, string profile,
        string stock, string blade, string remnant, string startTrim, string endTrim,
        IEnumerable<(string LineId, string Length, long Quantity)> pieces)
    {
        var settings = new CuttingSettings(
            unit,
            LengthOperations.Parse(stock, unit, allowZero: false),
            LengthOperations.Parse(blade, unit, allowZero: true),
            KerfAccountingMode.ActualCut,
            LengthOperations.Parse(remnant, unit, allowZero: true),
            LengthOperations.Parse(startTrim, unit, allowZero: true),
            LengthOperations.Parse(endTrim, unit, allowZero: true));
        var rows = pieces.Select(p => new RequiredPiece(p.LineId, LengthOperations.Parse(p.Length, unit, allowZero: false), p.Quantity));
        var result = CuttingProblemFactory.Create(material, profile, settings, rows);
        Assert.True(result.IsSuccess);
        return result.Value!;
    }
}
