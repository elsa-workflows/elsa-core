using Elsa.Dispatch.Spike.Tests.Infrastructure;
using Elsa.Dispatch.Wolverine.Spike;
using Elsa.Dispatch.Wolverine.Spike.Messages;
using Elsa.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;

namespace Elsa.Dispatch.Spike.Tests;

public sealed class WolverineDistributedDispatchTests(RabbitMqFixture rabbit) : DistributedDispatchContractTests(rabbit)
{
    protected override ConfigureDispatchAdapter ConfigureAdapter => (elsa, settings) =>
        elsa.UseWolverineDispatch(feature =>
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
        node.Services.GetRequiredService<IMessageBus>()
            .PublishAsync(new WorkflowDefinitionPublishedMessage(definitionVersionId, true))
            .AsTask();
}
