using Elsa.Agents.Activities.ActivityProviders;
using Elsa.Agents.Activities.Services;
using Elsa.Agents.Persistence.Notifications;
using Elsa.Mediator.Contracts;
using Elsa.Workflows;
using JetBrains.Annotations;

namespace Elsa.Agents.Activities.Handlers;

/// <summary>
/// Refreshes the agent activity registry when agent definitions change locally or on another node.
/// </summary>
[UsedImplicitly]
public class RefreshActivityRegistry :
    INotificationHandler<AgentDefinitionCreated>,
    INotificationHandler<AgentDefinitionUpdated>,
    INotificationHandler<AgentDefinitionDeleted>,
    INotificationHandler<AgentDefinitionsDeletedInBulk>,
    INotificationHandler<AgentDefinitionsChanged>
{
    private readonly Func<CancellationToken, Task> _refresh;

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshActivityRegistry"/> class.
    /// The <paramref name="refresher"/> is optional so the existing two-argument constructor call keeps working; dependency injection supplies it and enables coalesced refreshes.
    /// </summary>
    public RefreshActivityRegistry(IActivityRegistry activityRegistry, AgentActivityProvider agentActivityProvider, AgentActivityRegistryRefresher? refresher = null)
    {
        _refresh = refresher is null
            ? cancellationToken => activityRegistry.RefreshDescriptorsAsync(agentActivityProvider, cancellationToken)
            : refresher.RefreshAsync;
    }

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionCreated notification, CancellationToken cancellationToken) => _refresh(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionUpdated notification, CancellationToken cancellationToken) => _refresh(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionDeleted notification, CancellationToken cancellationToken) => _refresh(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionsDeletedInBulk notification, CancellationToken cancellationToken) => _refresh(cancellationToken);

    /// <inheritdoc />
    public Task HandleAsync(AgentDefinitionsChanged notification, CancellationToken cancellationToken) => _refresh(cancellationToken);
}
