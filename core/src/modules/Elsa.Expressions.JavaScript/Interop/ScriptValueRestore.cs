using System.Dynamic;
using System.Runtime.CompilerServices;
using Elsa.Expressions.JavaScript.ObjectConverters;
using Jint;

namespace Elsa.Expressions.JavaScript.Interop;

internal static class ScriptValueRestore
{
    private static readonly ConditionalWeakTable<Engine, ScriptValueGuardConverter> Converters = new();

    public static void Attach(Engine engine, ScriptValueGuardConverter converter) =>
        Converters.Add(engine, converter);

    public static object? Restore(Engine engine, object? value)
    {
        if (!Converters.TryGetValue(engine, out var converter) || !converter.ProducedScriptValue)
            return value;

        return Walk(value, new HashSet<object>(ReferenceEqualityComparer.Instance));
    }

    public static bool IsView(object? value) => value is IScriptValue;

    private static object? Walk(object? value, HashSet<object> seen)
    {
        if (value is null)
            return null;

        if (value is IScriptValue scriptValue && scriptValue.TryGetOriginal(out var original))
            return original;

        var type = value.GetType();
        if (type == typeof(object[]))
        {
            if (!seen.Add(value))
                return value;

            return RestoreArray((object[])value, seen);
        }

        if (type == typeof(ExpandoObject))
        {
            if (!seen.Add(value))
                return value;

            return RestoreExpando((IDictionary<string, object>)value, seen);
        }

        return value;
    }

    private static object RestoreArray(object[] array, HashSet<object> seen)
    {
        for (var i = 0; i < array.Length; i++)
        {
            var current = array[i];
            var restored = Walk(current, seen);
            if (!ReferenceEquals(current, restored))
                array[i] = restored!;
        }

        return array;
    }

    private static object RestoreExpando(IDictionary<string, object> dictionary, HashSet<object> seen)
    {
        foreach (var key in dictionary.Keys.ToList())
        {
            var current = dictionary[key];
            var restored = Walk(current, seen);
            if (!ReferenceEquals(current, restored))
                dictionary[key] = restored!;
        }

        return dictionary;
    }
}
