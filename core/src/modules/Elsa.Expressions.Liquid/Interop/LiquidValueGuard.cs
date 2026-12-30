using Elsa.Expressions.Liquid.Contracts;
using Fluid.Values;

namespace Elsa.Expressions.Liquid.Interop;

internal static class LiquidValueGuard
{
    /// <summary>
    /// Fluid value converter: mapped object, <see cref="NilValue.Instance"/> to withhold, or null for no conversion.
    /// </summary>
    public static object? Convert(object value, ILiquidValueMapper[] mappers, bool allowLiveHttpRequestAccess)
    {
        if (value is string || value.GetType().IsValueType)
            return null;

        foreach (var mapper in mappers)
        {
            if (mapper.TryMapToLiquid(value, out var mapped))
                return mapped ?? (object)NilValue.Instance;
        }

        if (allowLiveHttpRequestAccess)
            return null;

        if (AspNetHttpTypes.IsMatch(value))
            return NilValue.Instance;

        return null;
    }
}
