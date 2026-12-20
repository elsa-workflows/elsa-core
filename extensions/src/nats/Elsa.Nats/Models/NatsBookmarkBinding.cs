using Elsa.Nats.Stimuli;

namespace Elsa.Nats.Models;

/// <summary>
/// Associates a suspended workflow bookmark with the NATS stimulus that should resume it.
/// </summary>
public record NatsBookmarkBinding(
    string WorkflowInstanceId,
    string? CorrelationId,
    string BookmarkId,
    NatsMessageReceivedStimulus Stimulus,
    string? TenantId = null);
