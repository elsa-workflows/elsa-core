namespace Elsa.Agents.MassTransit.Messages;

/// <summary>
/// Signals that agent definitions changed and every node must refresh its agent activities.
/// </summary>
public record AgentDefinitionsChanged;
