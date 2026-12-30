using System.Diagnostics.CodeAnalysis;

namespace Elsa.Expressions.JavaScript.Interop;

/// <summary>
/// A value shown to JavaScript in place of a CLR object. Yields that object when the value is written back.
/// </summary>
internal interface IScriptValue
{
    /// <summary>
    /// The original CLR object, when it is still available.
    /// </summary>
    bool TryGetOriginal([NotNullWhen(true)] out object? original);
}
