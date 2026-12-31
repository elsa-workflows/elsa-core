using System.Diagnostics.CodeAnalysis;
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
        // Store the address as a string so scripts can still call toString() while writes cannot reach the original IPAddress.
        RemoteIpAddress = connection.RemoteIpAddress?.ToString();
        RemotePort = connection.RemotePort;
    }

    public string? RemoteIpAddress { get; }
    public int RemotePort { get; }

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = _original;
        return _original is not null;
    }
}
