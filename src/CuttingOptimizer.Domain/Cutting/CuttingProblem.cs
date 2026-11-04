using CuttingOptimizer.Domain.Settings;

namespace CuttingOptimizer.Domain.Cutting;

public sealed class CuttingProblem
{
    internal CuttingProblem(string material, string profile, CuttingSettings settings, IEnumerable<RequiredPiece> pieces)
    {
        Material = material;
        Profile = profile;
        Settings = settings;
        Pieces = Array.AsReadOnly(pieces.ToArray());
    }

    public string Material { get; }
    public string Profile { get; }
    public CuttingSettings Settings { get; }
    public IReadOnlyList<RequiredPiece> Pieces { get; }
}
