namespace CuttingOptimizer.Domain.Validation;

public sealed record ValidationError(string Field, string Reason);
