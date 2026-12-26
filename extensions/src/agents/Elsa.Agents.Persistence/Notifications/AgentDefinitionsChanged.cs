using Elsa.Mediator.Contracts;

namespace Elsa.Agents.Persistence.Notifications;

/// <summary>
/// Signals that agent definitions changed and the agent activity registry must be refreshed.
/// </summary>
public record AgentDefinitionsChanged : INotification;
