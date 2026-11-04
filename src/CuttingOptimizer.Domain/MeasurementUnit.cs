namespace CuttingOptimizer.Domain;

/// <summary>Shared human-readable identity metadata for measurement units.</summary>
public abstract class MeasurementUnit
{
    protected MeasurementUnit(string name, string symbol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        Name = name;
        Symbol = symbol;
    }

    /// <summary>Gets the unit's human-readable name.</summary>
    public string Name { get; }

    /// <summary>Gets the unit's display symbol.</summary>
    public string Symbol { get; }
}
