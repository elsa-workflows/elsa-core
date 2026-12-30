namespace Elsa.Expressions.JavaScript.Interop;

internal static class DataSetCellValues
{
    public static object? Convert(object? value)
    {
        if (value is null or DBNull)
            return null;

        if (value is byte[] bytes)
            return (byte[])bytes.Clone();

        if (IsPassThrough(value))
            return value;

        if (value is Array array and not byte[])
        {
            var converted = new object?[array.Length];
            for (var i = 0; i < array.Length; i++)
                converted[i] = Convert(array.GetValue(i));
            return converted;
        }

        return value.ToString();
    }

    private static bool IsPassThrough(object value) =>
        value is string
            or DateTime
            or DateTimeOffset
            or TimeSpan
            or Guid
            or decimal
            || value.GetType().IsPrimitive;
}
