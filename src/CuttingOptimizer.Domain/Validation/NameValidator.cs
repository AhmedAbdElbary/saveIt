namespace CuttingOptimizer.Domain.Validation;

public sealed class NameValidator : TextValidator
{
    protected override int MaximumScalarCount => 128;
    protected override string Normalize(string value) => value.Trim();
}
