using System.Text;
using NATS.Client.Core;

namespace Elsa.Nats.Models;

/// <summary>
/// Conversions between NATS client messages and Elsa's <see cref="NatsMessage"/> model.
/// </summary>
internal static class NatsMsgExtensions
{
    /// <summary>Converts a raw NATS message with a text payload into a <see cref="NatsMessage"/>.</summary>
    public static NatsMessage ToNatsMessage(this NatsMsg<byte[]> message)
    {
        var payload = message.Data is { Length: > 0 } ? Encoding.UTF8.GetString(message.Data) : string.Empty;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (message.Headers != null)
        {
            foreach (var header in message.Headers)
            {
                headers[header.Key] = header.Value.ToString();
            }
        }

        return new NatsMessage(message.Subject, payload, message.ReplyTo, headers);
    }

    /// <summary>Converts activity header inputs into NATS headers.</summary>
    public static NatsHeaders? ToNatsHeaders(IDictionary<string, object>? headers)
    {
        if (headers == null || headers.Count == 0)
        {
            return null;
        }

        var natsHeaders = new NatsHeaders();

        foreach (var header in headers)
        {
            natsHeaders[header.Key] = header.Value?.ToString() ?? string.Empty;
        }

        return natsHeaders;
    }
}
