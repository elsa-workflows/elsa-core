using Elsa.Dispatch.Rebus.Spike;
using Elsa.Dispatch.Rebus.Spike.Messages;
using Elsa.Dispatch.Spike.Tests.Infrastructure;
using Elsa.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Rebus.ServiceProvider;

namespace Elsa.Dispatch.Spike.Tests;

public sealed class RebusDistributedDispatchTests(RabbitMqFixture rabbit) : DistributedDispatchContractTests(rabbit)
{
    protected override ConfigureDispatchAdapter ConfigureAdapter => (elsa, settings) =>
        elsa.UseRebusDispatch(feature =>
        {
            feature.Options = new DispatchSpikeOptions
            {
                RabbitMqConnectionString = settings.RabbitMqConnectionString,
                NodeId = settings.NodeId,
                QueuePrefix = settings.QueuePrefix,
                ErrorQueueName = settings.ErrorQueueName,
                RetryCount = settings.RetryCount
            };
        });

    protected override Task PublishDefinitionPublishedAsync(ElsaNode node, string definitionVersionId) =>
        node.Services.GetRequiredService<IBusRegistry>()
            .GetBus(RebusBusKeys.Broadcast)
            .Publish(new WorkflowDefinitionPublishedMessage(definitionVersionId, true));
}
