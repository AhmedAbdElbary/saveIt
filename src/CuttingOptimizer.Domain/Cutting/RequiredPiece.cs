namespace CuttingOptimizer.Domain.Cutting;

/// <summary>Immutable demand row; the problem factory validates identity, length, and quantity.</summary>
public sealed class RequiredPiece(string? lineId, Length length, long quantity)
{
    /// <summary>Ordinal, case-sensitive line identity; identifiers are never trimmed.</summary>
    public string? LineId { get; } = lineId;

    /// <summary>Physical length of each requested piece, independent of display units.</summary>
    public Length Length { get; } = length;

    /// <summary>Number of pieces requested by this row, counted before any expansion.</summary>
    public long Quantity { get; } = quantity;
}
