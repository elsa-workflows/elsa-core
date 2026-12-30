using System.Collections.ObjectModel;

namespace Elsa.Http;

/// <summary>
/// A case-insensitive, read-only string dictionary used by the HTTP request view.
/// Missing keys return null rather than throwing.
/// </summary>
internal sealed class HttpRequestStringDictionary : ReadOnlyDictionary<string, string>
{
    public HttpRequestStringDictionary(IEnumerable<KeyValuePair<string, string>> items)
        : base(ToCaseInsensitive(items))
    {
    }

    /// <summary>
    /// Gets the value for <paramref name="key"/>, or <c>null</c> if the key is absent.
    /// </summary>
    public new string? this[string key] => TryGetValue(key, out var value) ? value : null;

    private static Dictionary<string, string> ToCaseInsensitive(IEnumerable<KeyValuePair<string, string>> items)
    {
        var dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in items)
            dictionary[key] = value;
        return dictionary;
    }
}
