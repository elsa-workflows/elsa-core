# HTTP request view in JavaScript and Liquid

JavaScript and Liquid expressions that read an inbound HTTP request now receive a read-only view of that request instead of the live ASP.NET Core `HttpRequest`.

The HTTP Endpoint activity still stores the live request as its result. C# activity code, Variable/Input/Output expressions, and C# or Python scripts are unchanged.

The view includes method, scheme, path, host, query, route values, non-credential headers, and a small HTTP context (trace id, remote address, user name). It does not include body, form, cookies, features, request services, or the response. Use `ParsedContent` and `Files` for body and uploads, and `WriteHttpResponse` to write a response.

Compared with the live request:

- Credential headers are omitted.
- Cookies are unavailable.
- Claims and `IsInRole` are unavailable; only `User.Identity.Name` and `IsAuthenticated` are on the view.
- Header and query values are strings instead of `StringValues`, so multiple values are comma-joined and `.Count` or `[0]` now act on a string.
- `HttpContext.Connection.RemoteIpAddress` is a string (`IPAddress.ToString()`), not a live `IPAddress`. Scripts can still call `.toString()`.
- Missing header, query, and route keys return null.
- `IServiceProvider` and `IConfiguration` no longer reach scripts by default.

To restore the previous JavaScript or Liquid behavior:

```csharp
elsa.UseJavaScript(options => options.AllowLiveHttpRequestAccess = true);
elsa.UseLiquid(liquid => liquid.FluidOptions += options => options.AllowLiveHttpRequestAccess = true);
```

The bundled server host (`Elsa.Server.Web`) also reads `JavaScript:AllowLiveHttpRequestAccess` (env `JavaScript__AllowLiveHttpRequestAccess`) and `Liquid:AllowLiveHttpRequestAccess` (env `Liquid__AllowLiveHttpRequestAccess`). The `apps/` `Elsa.Server` host binds the JavaScript key. The two Studio hosts (`Elsa.Server.Studio.BlazorServer` and `Elsa.Server.Studio.BlazorWasm`) bind both the JavaScript and Liquid keys. Those bindings take effect when the images consume Elsa packages that include this view. Custom hosts and projects created from the templates set the option in code. Shell hosts have the same settings on the JavaScript and Liquid features. `AllowClrAccess=true` also keeps the live request for JavaScript. `AllowConfigurationAccess` does not. The live object gives broad access to the server. Enable live request access only when every workflow author is trusted with that object.
