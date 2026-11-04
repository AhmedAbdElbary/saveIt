namespace CuttingOptimizer.Domain.Validation;

public sealed class NameValidator : TextValidator
{
    /// <summary>Fixed name contract in Unicode scalars after trimming; unrelated to cutting dimensions.</summary>
    protected override int MaximumScalarCount => 128;
    protected override string Normalize(string value) => value.Trim();
}
