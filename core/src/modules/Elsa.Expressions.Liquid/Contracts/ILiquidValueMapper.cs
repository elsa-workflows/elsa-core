namespace Elsa.Expressions.Liquid.Contracts;

/// <summary>
/// Maps CLR values before they are exposed to Liquid templates.
/// </summary>
internal interface ILiquidValueMapper
{
    /// <summary>
    /// Converts a CLR value before Fluid wraps it.
    /// </summary>
    bool TryMapToLiquid(object value, out object? mapped);
}
