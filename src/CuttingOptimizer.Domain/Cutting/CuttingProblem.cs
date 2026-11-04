using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Immutable, structurally validated input; creation does not establish cutting feasibility.</summary>
public sealed class CuttingProblem
{
    internal CuttingProblem(string material, string profile, CuttingSettings settings, IEnumerable<RequiredPiece> pieces)
    {
        Material = material;
        Profile = profile;
        Settings = settings;
        Pieces = Array.AsReadOnly(pieces.ToArray());
    }

    /// <summary>Material name with edge whitespace removed and original Unicode composition preserved.</summary>
    public string Material { get; }

    /// <summary>Profile name with edge whitespace removed and original Unicode composition preserved.</summary>
    public string Profile { get; }

    /// <summary>Immutable settings validated together with this demand.</summary>
    public CuttingSettings Settings { get; }

    /// <summary>Read-only demand snapshot; quantities remain unexpanded.</summary>
    public IReadOnlyList<RequiredPiece> Pieces { get; }
}
