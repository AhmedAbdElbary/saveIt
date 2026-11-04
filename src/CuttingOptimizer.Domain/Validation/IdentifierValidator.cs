using System.Text;

namespace CuttingOptimizer.Domain.Validation;

public sealed class IdentifierValidator : TextValidator
{
    /// <summary>Fixed identity contract, not an operational resource setting; preserves bounded line identifiers.</summary>
    protected override int MaximumScalarCount => 64;

    protected override bool IsAllowed(Rune scalar) =>
        scalar.Value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-';
}
