using System.Collections;

namespace Elsa.Expressions.JavaScript.Interop;

internal static class ScriptValueRestore
{
    public static object? Restore(object? value) =>
        Walk(value, new HashSet<object>(ReferenceEqualityComparer.Instance));

    public static bool IsView(object? value) => value is IScriptValue;

    private static object? Walk(object? value, HashSet<object> seen)
    {
        if (value is null)
            return null;

        if (value is IScriptValue scriptValue && scriptValue.TryGetOriginal(out var original))
            return original;

        if (value is string || value.GetType().IsValueType)
            return value;

        if (!seen.Add(value))
            return value;

        switch (value)
        {
            case IDictionary<string, object> objects:
                return RestoreDictionary(objects, seen);
            case IDictionary dictionary:
                return RestoreDictionary(dictionary, seen);
            case IList list:
                return RestoreList(list, seen);
            default:
                return value;
        }
    }

    private static object RestoreDictionary(IDictionary<string, object> dictionary, HashSet<object> seen)
    {
        if (!dictionary.IsReadOnly)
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

        Dictionary<string, object>? copy = null;
        foreach (var key in dictionary.Keys.ToList())
        {
            var current = dictionary[key];
            var restored = Walk(current, seen);
            if (copy is null && ReferenceEquals(current, restored))
                continue;
            if (copy is null)
                copy = new Dictionary<string, object>(dictionary, StringComparer.Ordinal);
            copy[key] = restored!;
        }

        return copy ?? dictionary;
    }

    private static object RestoreDictionary(IDictionary dictionary, HashSet<object> seen)
    {
        if (!dictionary.IsReadOnly)
        {
            foreach (var key in dictionary.Keys.Cast<object>().ToList())
            {
                var current = dictionary[key];
                var restored = Walk(current, seen);
                if (!ReferenceEquals(current, restored))
                    dictionary[key] = restored;
            }

            return dictionary;
        }

        Hashtable? copy = null;
        foreach (DictionaryEntry entry in dictionary)
        {
            var restored = Walk(entry.Value, seen);
            if (copy is null && ReferenceEquals(entry.Value, restored))
                continue;
            if (copy is null)
            {
                copy = new Hashtable();
                foreach (DictionaryEntry existing in dictionary)
                    copy[existing.Key] = existing.Value;
            }

            copy[entry.Key] = restored;
        }

        return copy ?? dictionary;
    }

    private static object RestoreList(IList list, HashSet<object> seen)
    {
        if (!list.IsReadOnly)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var current = list[i];
                var restored = Walk(current, seen);
                if (!ReferenceEquals(current, restored))
                    list[i] = restored;
            }

            return list;
        }

        List<object?>? copy = null;
        for (var i = 0; i < list.Count; i++)
        {
            var current = list[i];
            var restored = Walk(current, seen);
            if (copy is null && ReferenceEquals(current, restored))
                continue;
            if (copy is null)
            {
                copy = new List<object?>(list.Count);
                for (var j = 0; j < list.Count; j++)
                    copy.Add(list[j]);
            }

            copy[i] = restored;
        }

        return copy ?? list;
    }
}
