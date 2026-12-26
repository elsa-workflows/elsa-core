using Elsa.Agents.Activities.Features;
using Elsa.Agents.MassTransit.Consumers;
using Elsa.Extensions;
using Elsa.Features.Abstractions;
using Elsa.Features.Attributes;
using Elsa.Features.Services;
using Elsa.ServiceBus.MassTransit.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agents.MassTransit.Features;

/// <summary>
/// Distributes agent definition changes to every node over MassTransit, using the same notification → bus → consumer shape as workflow definition events.
/// </summary>
[DependsOn(typeof(MassTransitFeature))]
[DependsOn(typeof(AgentActivitiesFeature))]
public class MassTransitAgentsFeature(IModule module) : FeatureBase(module)
{
    /// <inheritdoc />
    public override void Configure()
    {
        Module.AddMassTransitConsumer<AgentDefinitionsChangedConsumer>("elsa-agent-def-upd", true, true);
    }

    /// <inheritdoc />
    public override void Apply()
    {
        Services.AddNotificationHandlersFrom(GetType());
    }
}
