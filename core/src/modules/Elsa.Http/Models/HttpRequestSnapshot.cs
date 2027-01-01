using System.Diagnostics.CodeAnalysis;
using Elsa.Expressions.JavaScript.Interop;
using Microsoft.AspNetCore.Http;

namespace Elsa.Http;

/// <summary>
/// A read-only view of an inbound ASP.NET Core HTTP request for JavaScript and Liquid expressions.
/// </summary>
internal sealed class HttpRequestSnapshot : IScriptValue
{
    private readonly HttpRequest? _original;

    public HttpRequestSnapshot(HttpRequest request)
    {
        _original = request;
        Method = request.Method;
        Scheme = request.Scheme;
        IsHttps = request.IsHttps;
        Protocol = request.Protocol;
        ContentType = request.ContentType;
        ContentLength = request.ContentLength;
        HasFormContentType = request.HasFormContentType;
        Path = request.Path;
        PathBase = request.PathBase;
        QueryString = request.QueryString;
        Host = request.Host;
        Headers = new HttpRequestStringDictionary(
            request.Headers is null
                ? []
                : request.Headers
                    .Where(header => !HttpCredentialHeaders.IsCredentialHeader(header.Key))
                    .Select(header => new KeyValuePair<string, string>(header.Key, header.Value.ToString())));
        Query = new HttpRequestStringDictionary(
            request.Query is null
                ? []
                : request.Query.Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value.ToString())));
        RouteValues = new HttpRequestStringDictionary(
            request.RouteValues is null
                ? []
                : request.RouteValues.Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value?.ToString() ?? "")));
        HttpContext = request.HttpContext is { } httpContext ? new HttpContextSnapshot(httpContext) : null;
    }

    public string Method { get; }
    public string Scheme { get; }
    public bool IsHttps { get; }
    public string Protocol { get; }
    public string? ContentType { get; }
    public long? ContentLength { get; }
    public bool HasFormContentType { get; }
    public PathString Path { get; }
    public PathString PathBase { get; }
    public QueryString QueryString { get; }
    public HostString Host { get; }
    public HttpRequestStringDictionary Headers { get; }
    public HttpRequestStringDictionary Query { get; }
    public HttpRequestStringDictionary RouteValues { get; }
    public HttpContextSnapshot? HttpContext { get; }

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = _original;
        return _original is not null;
    }
}
