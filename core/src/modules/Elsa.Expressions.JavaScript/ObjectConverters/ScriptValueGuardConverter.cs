using System.Diagnostics.CodeAnalysis;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.JavaScript.Interop;
using Jint;
using Jint.Native;
using Jint.Runtime.Interop;

namespace Elsa.Expressions.JavaScript.ObjectConverters;

/// <summary>
/// Converts inbound HTTP request values into a read-only view before JavaScript wraps them.
/// </summary>
internal sealed class ScriptValueGuardConverter(IJavaScriptValueMapper[] mappers, bool allowLiveHttpRequestAccess) : IObjectConverter
{
    public bool ProducedScriptValue { get; private set; }

    public static Type[] CollectHandledTypes(IJavaScriptValueMapper[] mappers, bool allowLiveHttpRequestAccess)
    {
        var handled = mappers.SelectMany(mapper => mapper.GetHandledTypes()).ToHashSet();
        if (allowLiveHttpRequestAccess)
            return handled.ToArray();

        foreach (var type in AspNetHttpTypes.GetKnownTypes())
            handled.Add(type);

        return handled.ToArray();
    }

    public bool TryConvert(Engine engine, object value, [NotNullWhen(true)] out JsValue? result)
    {
        if (value is IScriptValue)
        {
            result = JsValue.Undefined;
            return false;
        }

        foreach (var mapper in mappers)
        {
            if (mapper.TryMapToJavaScript(value, out var mapped))
            {
                if (mapped is IScriptValue)
                    ProducedScriptValue = true;

                result = mapped is null ? JsValue.Null : JsValue.FromObject(engine, mapped);
                return true;
            }
        }

        if (allowLiveHttpRequestAccess)
        {
            result = JsValue.Undefined;
            return false;
        }

        if (AspNetHttpTypes.IsMatch(value))
        {
            result = JsValue.Null;
            return true;
        }

        result = JsValue.Undefined;
        return false;
    }
}
