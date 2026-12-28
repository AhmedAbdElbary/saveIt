namespace CuttingOptimizer.Domain.Validation;

/// <summary>Validation notification, not a public API error-envelope or machine-code contract.</summary>
/// <param name="Field">Input field path associated with the failure.</param>
/// <param name="Reason">Human-readable explanation of the rejected input.</param>
public sealed record ValidationError(string Field, string Reason);
