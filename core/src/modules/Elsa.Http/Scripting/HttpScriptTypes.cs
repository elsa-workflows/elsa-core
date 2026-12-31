using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;

namespace Elsa.Http.Scripting;

/// <summary>
/// CLR types the HTTP request mapper handles.
/// </summary>
internal static class HttpScriptTypes
{
    public static readonly Type[] Handled =
    [
        typeof(HttpRequest),
        typeof(HttpContext),
        typeof(HttpResponse),
        typeof(ConnectionInfo),
        typeof(IFeatureCollection),
        typeof(IServiceProvider),
        typeof(IConfiguration)
    ];
}
