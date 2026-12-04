namespace Elsa.Dispatch.Wolverine.Spike;

/// <summary>
/// Explicit adapter settings. Retry count and the error queue are never left to library defaults.
/// </summary>
public class DispatchSpikeOptions
{
    public string RabbitMqConnectionString { get; set; } = "";
    public string NodeId { get; set; } = Guid.NewGuid().ToString("N");
    public string QueuePrefix { get; set; } = "elsa-wolverine-spike";

    /// <summary>
    /// Number of retries after the first attempt. Total deliveries = RetryCount + 1, then the error queue.
    /// </summary>
    public int RetryCount { get; set; } = 2;

    public string ErrorQueueName { get; set; } = "elsa-wolverine-spike-error";

    public string WorkQueueName => $"{QueuePrefix}-work";
    public string BroadcastExchangeName => $"{QueuePrefix}-broadcast";
    public string BroadcastQueueName => $"{QueuePrefix}-broadcast-{NodeId}";
}
