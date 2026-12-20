namespace Elsa.Nats.Stimuli;

/// <summary>
/// The stimulus payload stored on a trigger or bookmark created by <see cref="Activities.NatsMessageReceived"/>.
/// </summary>
public class NatsMessageReceivedStimulus
{
    /// <summary>The name of the NATS connection to listen on.</summary>
    public required string ConnectionName { get; set; }

    /// <summary>The set of subject patterns to subscribe to. Supports the NATS <c>*</c> and <c>&gt;</c> wildcards.</summary>
    public required ICollection<string> Subjects { get; set; } = [];

    /// <summary>
    /// The queue group to subscribe with, if any. When specified, messages are load-balanced
    /// across the members of the group instead of being delivered to every subscriber.
    /// </summary>
    public string? QueueGroup { get; set; }
}
