using System.Diagnostics.CodeAnalysis;
using Elsa.Expressions.JavaScript.Interop;
using Microsoft.AspNetCore.Http;

namespace Elsa.Http;

/// <summary>
/// A read-only view of selected <see cref="HttpContext"/> values for an inbound HTTP request.
/// </summary>
internal sealed class HttpContextSnapshot : IScriptValue
{
    private readonly HttpContext? _original;

    public HttpContextSnapshot(HttpContext httpContext)
    {
        _original = httpContext;
        TraceIdentifier = httpContext.TraceIdentifier;
        Connection = new HttpConnectionSnapshot(httpContext.Connection);
        User = new HttpUserSnapshot(httpContext.User);
    }

    public string TraceIdentifier { get; }
    public HttpConnectionSnapshot Connection { get; }
    public HttpUserSnapshot User { get; }

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = _original;
        return _original is not null;
    }
}
