using System.Security.Cryptography;
using System.Text;
using Rebus.AzureServiceBus.NameFormat;

namespace Elsa.ServiceBus.Rebus.AzureServiceBus.Configurators;

/// <summary>
/// Keeps subscription names within the Azure Service Bus limit. Rebus names the subscription of an instance after its queue, and
/// the queue name of a broadcast instance (prefix, shell id, broadcast name and a 32-character instance id) can be longer than
/// the limit of 50 characters.
/// </summary>
/// <remarks>
/// A name that is too long becomes its first characters followed by a hash of the whole name, so it is still readable, stays the
/// same for the same queue and differs between instances. Queue and topic names are not changed.
/// </remarks>
internal sealed class ShortSubscriptionNameFormatter(INameFormatter inner) : INameFormatter
{
    /// <summary>The longest subscription name Azure Service Bus accepts.</summary>
    internal const int MaxSubscriptionNameLength = 50;

    private const int HashLength = 32;
    private const int ReadableLength = MaxSubscriptionNameLength - HashLength - 1;

    /// <inheritdoc />
    public string FormatQueueName(string queueName) => inner.FormatQueueName(queueName);

    /// <inheritdoc />
    public string FormatTopicName(string topicName) => inner.FormatTopicName(topicName);

    /// <inheritdoc />
    public string FormatSubscriptionName(string subscriptionName)
    {
        var name = inner.FormatSubscriptionName(subscriptionName);
        if (name.Length <= MaxSubscriptionNameLength)
            return name;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..HashLength].ToLowerInvariant();
        return $"{name[..ReadableLength]}-{hash}";
    }
}
