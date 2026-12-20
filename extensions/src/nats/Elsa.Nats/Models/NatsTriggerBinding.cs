using Elsa.Nats.Stimuli;
using Elsa.Workflows.Activities;

namespace Elsa.Nats.Models;

/// <summary>
/// Associates a workflow trigger with the NATS stimulus that should activate it.
/// </summary>
public record NatsTriggerBinding(
    Workflow Workflow,
    string TriggerId,
    string TriggerActivityId,
    NatsMessageReceivedStimulus Stimulus,
    string? TenantId = null);
