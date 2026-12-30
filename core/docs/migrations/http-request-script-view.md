# HTTP request view in JavaScript and Liquid

JavaScript and Liquid expressions that read an inbound HTTP request now receive a read-only view of that request instead of the live ASP.NET Core `HttpRequest`.

The HTTP Endpoint activity still stores the live request as its result. C# activity code, Variable/Input/Output expressions, and C# or Python scripts are unchanged.

The view includes method, scheme, path, host, query, route values, non-credential headers, and a small HTTP context (trace id, remote address, user name). It does not include body, form, cookies, features, request services, or the response. Use `ParsedContent` and `Files` for body and uploads, and `WriteHttpResponse` to write a response.

To restore the previous JavaScript or Liquid behavior:

```csharp
elsa.UseJavaScript(options => options.AllowLiveHttpRequestAccess = true);
elsa.UseLiquid(liquid => liquid.FluidOptions += options => options.AllowLiveHttpRequestAccess = true);
```

Or set `JavaScript__AllowLiveHttpRequestAccess=true` and/or `Liquid__AllowLiveHttpRequestAccess=true`. Shell hosts have the same settings on the JavaScript and Liquid features. `AllowClrAccess=true` also keeps the live request for JavaScript. `AllowConfigurationAccess` does not. The live object gives broad access to the server. Enable live request access only when every workflow author is trusted with that object.
