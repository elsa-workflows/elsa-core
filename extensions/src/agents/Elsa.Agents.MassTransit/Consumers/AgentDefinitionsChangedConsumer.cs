using JetBrains.Annotations;
using MassTransit;
using AgentDefinitionsChangedNotification = Elsa.Agents.Persistence.Notifications.AgentDefinitionsChanged;
using AgentDefinitionsChangedMessage = Elsa.Agents.MassTransit.Messages.AgentDefinitionsChanged;
using INotificationSender = Elsa.Mediator.Contracts.INotificationSender;

namespace Elsa.Agents.MassTransit.Consumers;

/// <summary>
/// Handles the distributed "agent definitions changed" signal by raising the local notification that refreshes the agent activities.
/// </summary>
[PublicAPI]
public class AgentDefinitionsChangedConsumer(INotificationSender notificationSender) : IConsumer<AgentDefinitionsChangedMessage>
{
    /// <inheritdoc />
    public Task Consume(ConsumeContext<AgentDefinitionsChangedMessage> context) =>
        notificationSender.SendAsync(new AgentDefinitionsChangedNotification(), context.CancellationToken);
}
