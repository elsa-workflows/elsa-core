namespace Elsa.ServiceBus.AzureServiceBus.Services;

/// <summary>
/// Thrown when a second tenant requests a worker for an Azure Service Bus entity that is already bound.
/// The message does not include tenant IDs.
/// </summary>
internal sealed class WorkerTenantConflictException(
    string queueOrTopic,
    string? subscription,
    string? ownerTenantId,
    string? incomingTenantId)
    : InvalidOperationException("The Azure Service Bus entity is already bound to another tenant.")
{
    public string QueueOrTopic { get; } = queueOrTopic;
    public string? Subscription { get; } = subscription;
    public string? OwnerTenantId { get; } = ownerTenantId;
    public string? IncomingTenantId { get; } = incomingTenantId;
}