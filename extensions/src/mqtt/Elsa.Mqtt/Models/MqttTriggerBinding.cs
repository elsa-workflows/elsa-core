using Elsa.Common.Multitenancy;
using Elsa.Mqtt.Stimuli;
using Elsa.Workflows.Activities;

namespace Elsa.Mqtt.Models;

/// <summary>
/// Associates a workflow trigger with the MQTT stimulus that should activate it.
/// </summary>
public record MqttTriggerBinding(
    Workflow Workflow,
    string TriggerId,
    string TriggerActivityId,
    MqttMessageReceivedStimulus Stimulus)
{
    /// <summary>
    /// The tenant in whose context this binding was created. Null or the default tenant is the default tenant.
    /// </summary>
    public Tenant? Tenant { get; init; }

    /// <summary>
    /// The tenant ID of <see cref="Tenant"/>. Empty or null is the default tenant.
    /// </summary>
    public string? TenantId => Tenant?.Id;
}
