using System.ComponentModel;
using Microsoft.Extensions.Configuration;

namespace Elsa.Expressions.JavaScript.Interop;

/// <summary>
/// Resolves ASP.NET HTTP types once by assembly-qualified name.
/// </summary>
internal static class AspNetHttpTypes
{
    private static readonly Type[] Known = Create();

    private static Type[] Create()
    {
        Type?[] candidates =
        [
            typeof(IServiceProvider),
            typeof(IConfiguration),
            Type.GetType("Microsoft.AspNetCore.Http.HttpRequest, Microsoft.AspNetCore.Http.Abstractions"),
            Type.GetType("Microsoft.AspNetCore.Http.HttpContext, Microsoft.AspNetCore.Http.Abstractions"),
            Type.GetType("Microsoft.AspNetCore.Http.HttpResponse, Microsoft.AspNetCore.Http.Abstractions"),
            Type.GetType("Microsoft.AspNetCore.Http.ConnectionInfo, Microsoft.AspNetCore.Http.Abstractions"),
            Type.GetType("Microsoft.AspNetCore.Http.Features.IFeatureCollection, Microsoft.Extensions.Features")
        ];
        return candidates.OfType<Type>().ToArray();
    }

    public static Type[] GetKnownTypes() => Known;

    public static bool IsMatch(object value)
    {
        foreach (var type in Known)
        {
            if (type == typeof(IServiceProvider) && value is IComponent)
                continue;

            if (type.IsInstanceOfType(value))
                return true;
        }

        return false;
    }

    public static bool IsHttpRequestOrResponse(Type type)
    {
        foreach (var known in Known)
        {
            if (known.Name is "HttpRequest" or "HttpResponse" && known.IsAssignableFrom(type))
                return true;
        }

        return false;
    }
}
