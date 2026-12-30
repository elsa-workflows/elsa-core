namespace Elsa.Expressions.JavaScript.Contracts;

/// <summary>
/// Maps a CLR value before it is wrapped for JavaScript.
/// </summary>
internal interface IJavaScriptValueMapper
{
    /// <summary>
    /// Types to register with the JavaScript object converter right now. Empty when this mapper is not mapping.
    /// </summary>
    IReadOnlyList<Type> GetHandledTypes();

    /// <summary>
    /// Converts a CLR value before it is wrapped for JavaScript.
    /// </summary>
    bool TryMapToJavaScript(object value, out object? mapped);
}
