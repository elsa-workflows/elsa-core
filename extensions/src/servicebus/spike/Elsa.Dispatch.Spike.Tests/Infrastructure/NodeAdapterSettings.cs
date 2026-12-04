using Elsa.Features.Services;

namespace Elsa.Dispatch.Spike.Tests.Infrastructure;

public sealed record NodeAdapterSettings(
    string RabbitMqConnectionString,
    string NodeId,
    string QueuePrefix,
    string ErrorQueueName,
    int RetryCount);

public delegate void ConfigureDispatchAdapter(IModule elsa, NodeAdapterSettings settings);
