using Elsa.Agents.Persistence.Notifications;
using Elsa.Mediator.Contracts;
using JetBrains.Annotations;
using MassTransit;
using Distributed = Elsa.Agents.MassTransit.Messages;

namespace Elsa.Agents.MassTransit.Handlers;

/// <summary>
/// Publishes a single "agent definitions changed" signal to the other nodes when an agent definition changes.
/// </summary>
[UsedImplicitly]
public class DistributedAgentDefinitionNotificationsHandler(IBus bus) :
    INotificationHandler<AgentDefinitionCreated>,
    INotificationHandler<AgentDefinitionUpdated>,
    INotificationHandler<AgentDefinitionDeleted>,
    INotificationHandler<AgentDefinitionsDeletedInBulk>
{
    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionCreated notification, CancellationToken cancellationToken) => PublishAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionUpdated notification, CancellationToken cancellationToken) => PublishAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionDeleted notification, CancellationToken cancellationToken) => PublishAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionsDeletedInBulk notification, CancellationToken cancellationToken) => PublishAsync(cancellationToken);

    private Task PublishAsync(CancellationToken cancellationToken) =>
        bus.Publish(new Distributed.AgentDefinitionsChanged(), cancellationToken);
}
