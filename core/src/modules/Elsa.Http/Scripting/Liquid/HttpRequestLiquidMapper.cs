using Elsa.Expressions.Liquid.Contracts;
using Elsa.Expressions.Liquid.Interop;
using Elsa.Expressions.Liquid.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Elsa.Http.Scripting.Liquid;

/// <summary>
/// Supplies Liquid with a read-only view of inbound HTTP requests.
/// </summary>
internal sealed class HttpRequestLiquidMapper(IOptions<FluidOptions> fluidOptions) : ILiquidValueMapper
{
    public bool TryMapToLiquid(object value, out object? mapped)
    {
        if (fluidOptions.Value.AllowLiveHttpRequestAccess)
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
                mapped = null;
                return true;
            case IServiceProvider when AspNetHttpTypes.IsAdoNetValue(value):
                mapped = null;
                return false;
            case IServiceProvider:
            case IConfiguration:
                mapped = null;
                return true;
            default:
                mapped = null;
                return false;
        }
    }
}
