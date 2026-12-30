namespace Elsa.ServiceBus.AzureServiceBus.Services;

/// <summary>
/// Thrown when a second tenant requests a worker for an Azure Service Bus entity that is already bound.
/// The message does not include tenant IDs.
/// </summary>
internal sealed class WorkerTenantConflictException()
    : InvalidOperationException("The Azure Service Bus entity is already bound to another tenant.");