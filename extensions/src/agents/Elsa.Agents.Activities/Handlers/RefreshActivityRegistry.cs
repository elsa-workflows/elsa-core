using Elsa.Agents.Activities.Services;
using Elsa.Agents.Persistence.Notifications;
using Elsa.Mediator.Contracts;
using JetBrains.Annotations;

namespace Elsa.Agents.Activities.Handlers;

/// <summary>
/// Refreshes the agent activity registry when agent definitions change locally or on another node.
/// </summary>
[UsedImplicitly]
public class RefreshActivityRegistry(AgentActivityRegistryRefresher refresher) :
    INotificationHandler<AgentDefinitionCreated>,
    INotificationHandler<AgentDefinitionUpdated>,
    INotificationHandler<AgentDefinitionDeleted>,
    INotificationHandler<AgentDefinitionsDeletedInBulk>,
    INotificationHandler<AgentDefinitionsChanged>
{
    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionCreated notification, CancellationToken cancellationToken) => refresher.RefreshAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionUpdated notification, CancellationToken cancellationToken) => refresher.RefreshAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionDeleted notification, CancellationToken cancellationToken) => refresher.RefreshAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionsDeletedInBulk notification, CancellationToken cancellationToken) => refresher.RefreshAsync(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionsChanged notification, CancellationToken cancellationToken) => refresher.RefreshAsync(cancellationToken);
}
