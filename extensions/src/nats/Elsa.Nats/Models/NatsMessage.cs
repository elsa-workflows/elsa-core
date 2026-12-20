namespace Elsa.Nats.Models;

/// <summary>
/// Represents a message received from or sent to NATS.
/// </summary>
/// <param name="Subject">The subject the message was received on, or published to.</param>
/// <param name="Message">The message payload decoded as UTF-8 text.</param>
/// <param name="ReplyTo">The reply subject, if the message was sent as a request.</param>
/// <param name="Headers">The message headers, if any.</param>
public record NatsMessage(
    string Subject,
    string Message,
    string? ReplyTo,
    IReadOnlyDictionary<string, string> Headers);
