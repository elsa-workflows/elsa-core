using System.Diagnostics.CodeAnalysis;
using System.Net;
using Elsa.Expressions.JavaScript.Interop;
using Microsoft.AspNetCore.Http;

namespace Elsa.Http;

/// <summary>
/// A read-only view of the remote connection for an inbound HTTP request.
/// </summary>
internal sealed class HttpConnectionSnapshot : IScriptValue
{
    private readonly ConnectionInfo? _original;

    public HttpConnectionSnapshot(ConnectionInfo connection)
    {
        _original = connection;
        RemoteIpAddress = connection.RemoteIpAddress;
        RemotePort = connection.RemotePort;
    }

    public IPAddress? RemoteIpAddress { get; }
    public int RemotePort { get; }

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = _original;
        return _original is not null;
    }
}
