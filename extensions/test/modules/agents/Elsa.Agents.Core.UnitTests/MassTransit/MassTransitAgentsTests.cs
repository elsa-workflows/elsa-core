using Elsa.Agents.MassTransit.Consumers;
using Elsa.Agents.MassTransit.Handlers;
using Elsa.Agents.Persistence.Entities;
using Elsa.Agents.Persistence.Notifications;
using Elsa.Mediator.Contracts;
using MassTransit;
using NSubstitute;
using AgentDefinitionsChangedMessage = Elsa.Agents.MassTransit.Messages.AgentDefinitionsChanged;
using AgentDefinitionsChangedNotification = Elsa.Agents.Persistence.Notifications.AgentDefinitionsChanged;

namespace Elsa.Agents.Core.UnitTests.MassTransit;

public class MassTransitAgentsTests
{
    [Fact]
    public async Task NotificationHandler_PublishesSingleChangedSignal_ForEveryAgentChange()
    {
        var bus = Substitute.For<IBus>();
        var handler = new DistributedAgentDefinitionNotificationsHandler(bus);
        var agent = new AgentDefinition();

        await handler.HandleAsync(new AgentDefinitionCreated(agent), CancellationToken.None);
        await handler.HandleAsync(new AgentDefinitionUpdated(agent), CancellationToken.None);
        await handler.HandleAsync(new AgentDefinitionDeleted(agent), CancellationToken.None);
        await handler.HandleAsync(new AgentDefinitionsDeletedInBulk(), CancellationToken.None);

        await bus.Received(4).Publish(Arg.Any<AgentDefinitionsChangedMessage>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consumer_RaisesLocalChangedNotification()
    {
        var sender = Substitute.For<INotificationSender>();
        var consumer = new AgentDefinitionsChangedConsumer(sender);
        var context = Substitute.For<ConsumeContext<AgentDefinitionsChangedMessage>>();
        context.CancellationToken.Returns(CancellationToken.None);

        await consumer.Consume(context);

        await sender.Received(1).SendAsync(
            Arg.Is<INotification>(notification => notification is AgentDefinitionsChangedNotification),
            CancellationToken.None);
    }
}
