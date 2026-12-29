using Elsa.Common.Multitenancy;
using Elsa.Mqtt.Stimuli;

namespace Elsa.Mqtt.Models;

/// <summary>
/// Associates a suspended workflow bookmark with the MQTT stimulus that should resume it.
/// </summary>
public record MqttBookmarkBinding(
    string WorkflowInstanceId,
    string? CorrelationId,
    string BookmarkId,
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
