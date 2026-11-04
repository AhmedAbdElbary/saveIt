namespace CuttingOptimizer.Domain.Cutting;

public sealed class RequiredPiece(string? lineId, Length length, long quantity)
{
    public string? LineId { get; } = lineId;
    public Length Length { get; } = length;
    public long Quantity { get; } = quantity;
}
