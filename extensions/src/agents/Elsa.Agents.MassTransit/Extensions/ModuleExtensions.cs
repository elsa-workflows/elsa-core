using Elsa.Agents;
using Elsa.Agents.Activities.Features;
using Elsa.Agents.MassTransit.Features;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>
/// Provides methods to install distributed agent definition notifications over MassTransit.
/// </summary>
public static class AgentMassTransitModuleExtensions
{
    /// <summary>
    /// Configures the agent activities feature to distribute agent definition changes over MassTransit.
    /// </summary>
    public static AgentActivitiesFeature UseMassTransit(this AgentActivitiesFeature agentActivitiesFeature, Action<MassTransitAgentsFeature>? configure = null)
    {
        agentActivitiesFeature.Module.Configure(configure);
        return agentActivitiesFeature;
    }

    /// <summary>
    /// Configures the agents feature to distribute agent definition changes over MassTransit.
    /// </summary>
    public static AgentsFeature UseMassTransit(this AgentsFeature agentsFeature, Action<MassTransitAgentsFeature>? configure = null)
    {
        agentsFeature.Module.Configure(configure);
        return agentsFeature;
    }
}
