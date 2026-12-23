using CuttingOptimizer.Domain;
using CuttingOptimizer.Domain.Cutting;

namespace CuttingOptimizer.Application.Preview;

/// <summary>
/// Named, bounded illustrative sample demand preset for the live settings preview.
/// Sample lengths are stored as exact internal physical values and never represent job demand or defaults.
/// </summary>
public sealed record PreviewSamplePreset(
    string Id,
    string Label,
    string Description,
    IReadOnlyList<RequiredPiece> Demand);

/// <summary>Catalog of approved illustrative sample presets for the settings preview UI (TA-026).</summary>
public static class PreviewSamplePresets
{
    public const string DisclosureText = "Illustrative sample demand (not job demand, excluded from settings exports)";

    public const string ExactFitSequenceId = "exact-fit-sequence";
    public const string NearEndBoundaryId = "near-end-boundary";
    public const string RemainderThresholdId = "remainder-threshold";
    public const string TrimmedBarId = "trimmed-bar";

    private static readonly IReadOnlyList<PreviewSamplePreset> Presets = BuildPresets();

    /// <summary>All available bounded illustrative sample demand presets.</summary>
    public static IReadOnlyList<PreviewSamplePreset> All
    {
        get
        {
            return Presets;
        }
    }

    /// <summary>Default illustrative preset selected when the preview initializes.</summary>
    public static PreviewSamplePreset Default
    {
        get
        {
            return Presets[0];
        }
    }

    /// <summary>Attempts to resolve a sample preset by its stable ordinal identifier.</summary>
    public static bool TryGetById(string? id, out PreviewSamplePreset? preset)
    {
        if (string.IsNullOrEmpty(id))
        {
            preset = null;
            return false;
        }

        foreach (var candidate in Presets)
        {
            if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
            {
                preset = candidate;
                return true;
            }
        }

        preset = null;
        return false;
    }

    private static IReadOnlyList<PreviewSamplePreset> BuildPresets()
    {
        var mm = LengthUnit.Millimeter;

        return Array.AsReadOnly(new[]
        {
            new PreviewSamplePreset(
                ExactFitSequenceId,
                "Exact-fit sequence (48, 49 mm)",
                "Illustrative pair: on 100 mm stock with a 3 mm blade and 0 trims, ActualCut places 48 mm (+3 mm kerf) then 49 mm as an exact fit with 0 extra kerf; ConservativePerPiece rejects 49 mm.",
                Array.AsReadOnly(new[]
                {
                    new RequiredPiece("S1", LengthOperations.Parse("48", mm, allowZero: false), 1),
                    new RequiredPiece("S2", LengthOperations.Parse("49", mm, allowZero: false), 1)
                })),
            new PreviewSamplePreset(
                NearEndBoundaryId,
                "Near-end cut (99 mm)",
                "Illustrative near-end piece matching the 100 mm / 3 mm / 99 mm policy example: full-kerf rejects 99 mm; AllowPartialKerfAtStockEnd accepts it with 1 mm accounted kerf and 2 mm blade overhang.",
                Array.AsReadOnly(new[]
                {
                    new RequiredPiece("S1", LengthOperations.Parse("99", mm, allowZero: false), 1)
                })),
            new PreviewSamplePreset(
                RemainderThresholdId,
                "Remainder threshold (50, 35 mm)",
                "Illustrative pair: on 100 mm stock with a 3 mm blade and 0 trims, sequential ActualCut leaves a 9 mm positive remainder to show reusable (>= threshold) versus scrap (< threshold).",
                Array.AsReadOnly(new[]
                {
                    new RequiredPiece("S1", LengthOperations.Parse("50", mm, allowZero: false), 1),
                    new RequiredPiece("S2", LengthOperations.Parse("35", mm, allowZero: false), 1)
                })),
            new PreviewSamplePreset(
                TrimmedBarId,
                "Trimmed bar (50, 54 mm)",
                "Illustrative pair matching the 120 mm bar with 5 mm start/end trims and 3 mm blade: balances 120 = 5 + 5 + 50 + 3 + 54 + 3 without extra trimming kerf.",
                Array.AsReadOnly(new[]
                {
                    new RequiredPiece("S1", LengthOperations.Parse("50", mm, allowZero: false), 1),
                    new RequiredPiece("S2", LengthOperations.Parse("54", mm, allowZero: false), 1)
                }))
        });
    }
}
