using System.ComponentModel;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.JavaScript.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Elsa.Http.Scripting.JavaScript;

/// <summary>
/// Supplies JavaScript with a read-only view of inbound HTTP requests.
/// </summary>
internal sealed class HttpRequestJavaScriptMapper(IOptions<JintOptions> jintOptions) : IJavaScriptValueMapper
{
    public IReadOnlyList<Type> GetHandledTypes() =>
        jintOptions.Value.AllowLiveHttpRequestAccess ? [] : HttpScriptTypes.Handled;

    public bool TryMapToJavaScript(object value, out object? mapped)
    {
        if (jintOptions.Value.AllowLiveHttpRequestAccess)
        {
            mapped = null;
            return false;
        }

        switch (value)
        {
            case HttpRequest request:
                mapped = new HttpRequestSnapshot(request);
                return true;
            case HttpContext httpContext:
                mapped = new HttpContextSnapshot(httpContext);
                return true;
            case ConnectionInfo connection:
                mapped = new HttpConnectionSnapshot(connection);
                return true;
            case HttpResponse:
            case IFeatureCollection:
            case IServiceProvider and not IComponent:
            case IConfiguration:
                mapped = null;
                return true;
            default:
                mapped = null;
                return false;
        }
    }
}
