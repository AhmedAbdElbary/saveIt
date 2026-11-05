namespace CuttingOptimizer.Domain.Validation;

/// <summary>Accepts Unicode names, trimming only edge whitespace while preserving case and composition.</summary>
public sealed class NameValidator : TextValidator
{
    /// <summary>Fixed name contract in Unicode scalars after trimming; unrelated to cutting dimensions.</summary>
    protected override int MaximumScalarCount
    {
        get
        {
            return 128;
        }
    }

    protected override string Normalize(string value)
    {
        return value.Trim();
    }
}
